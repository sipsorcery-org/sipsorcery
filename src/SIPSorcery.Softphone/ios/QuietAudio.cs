using System.Diagnostics;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// What the calls without the microphone send, as the page sends them on the desktop
/// (holdmusic.js): music on a call you've put on hold (the account's Hold is music on hold, the
/// default), silence on the rest, so their stream keeps flowing, the far end's media timers stay
/// happy and the NAT binding stays open. One thread, paced by the clock, 20 ms at a time to each.
/// </summary>
public sealed class QuietAudio : IDisposable
{
    private readonly Func<IReadOnlyList<(CallAudio Audio, bool Music)>> _calls;
    private readonly Thread _thread;
    private readonly Dictionary<CallAudio, int> _position = new();   // where each call is in the music
    private volatile bool _stop;

    /// <param name="calls">The calls to send to now, and whether each gets music; asked every 20 ms.</param>
    public QuietAudio(Func<IReadOnlyList<(CallAudio Audio, bool Music)>> calls)
    {
        _calls = calls;
        _thread = new Thread(Run) { IsBackground = true, Name = "quiet audio" };
        _thread.Start();
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        long next = 0;
        while (!_stop)
        {
            IReadOnlyList<(CallAudio Audio, bool Music)> calls;
            try { calls = _calls(); }
            catch { calls = []; }
            foreach (var (audio, music) in calls)
            {
                if (!audio.Live || audio.CodecRate <= 0) continue;
                int n = audio.CodecRate / 50;
                var frame = new float[n];
                if (music)
                {
                    var loop = HoldMusic.At(audio.CodecRate);
                    int at = _position.GetValueOrDefault(audio);
                    for (int i = 0; i < n; i++) frame[i] = loop[(at + i) % loop.Length];
                    _position[audio] = (at + n) % loop.Length;
                }
                audio.PushQuiet(frame);
            }
            // Forget the calls that have gone.
            if (_position.Count > calls.Count)
                foreach (var gone in _position.Keys.Where(a => !calls.Any(c => c.Audio == a)).ToList()) _position.Remove(gone);

            next += 20;
            long wait = next - clock.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep((int)wait);
            else if (wait < -200) next = clock.ElapsedMilliseconds;   // Fell well behind (suspended): carry on from now.
        }
    }

    public void Dispose() => _stop = true;
}

/// <summary>
/// The page's music on hold (holdmusic.js), made the same way: a few chords picked out gently on
/// a triangle wave, Fmaj7 Em7 Dm7 Cmaj7 at 84 beats a minute, about 23 s, played round and round.
/// Made once for each rate it's wanted at.
/// </summary>
public static class HoldMusic
{
    private const double Bpm = 84;
    private static readonly int[][] Chords = [[53, 57, 60, 64], [52, 55, 59, 62], [50, 53, 57, 60], [48, 52, 55, 59]];
    private static readonly int[] Arpeggio = [0, 1, 2, 3, 2, 1, 2, 3];
    private static readonly Dictionary<int, float[]> Made = new();

    public static float[] At(int rate)
    {
        lock (Made)
        {
            if (!Made.TryGetValue(rate, out var loop)) Made[rate] = loop = Make(rate);
            return loop;
        }
    }

    private static float[] Make(int rate)
    {
        double step = 60 / Bpm / 2;   // eighth notes
        int steps = Chords.Length * 16;
        var output = new float[(int)Math.Ceiling(steps * step * rate)];

        void Note(int midi, double at, double len, double level)
        {
            double freq = 440 * Math.Pow(2, (midi - 69) / 12.0);
            int start = (int)(at * rate), end = Math.Min(output.Length, (int)((at + len + 0.05) * rate));
            for (int i = start; i < end; i++)
            {
                double t = (double)i / rate - at;
                // The page's envelope: up to the level in 30 ms, then down exponentially to nothing at len.
                double gain = t < 0.03 ? 0.0001 + (level - 0.0001) * t / 0.03
                    : t < len ? level * Math.Pow(0.0001 / level, (t - 0.03) / (len - 0.03))
                    : 0;
                double phase = (freq * t) % 1;
                double triangle = phase < 0.25 ? 4 * phase : phase < 0.75 ? 2 - 4 * phase : 4 * phase - 4;
                output[i] += (float)(0.22 * gain * triangle);
            }
        }

        for (int i = 0; i < steps; i++)
        {
            var chord = Chords[i / 16];
            double at = i * step;
            // The last notes of the loop are cut short, so nothing rings over the join.
            double left = (steps - i) * step - 0.05;
            Note(chord[Arpeggio[i % 8]] + 12, at, Math.Min(step * 2.5, left), 0.35);
            if (i % 16 == 0) foreach (var m in chord.Take(3)) Note(m, at, Math.Min(step * 15, left), 0.12);
        }
        return output;
    }
}
