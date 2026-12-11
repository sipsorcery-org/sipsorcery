using System.Diagnostics;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// A stand-in for the microphone and speaker, paced by the clock: every 20 ms it sends a beep
/// pattern (440 Hz, a fifth of a second each second) and reads 20 ms of the jitter buffer,
/// noting how loud what it read was. For testing the call without the audio hardware: in the
/// Windows harness, and on the phone when the audio engine doesn't start or there's no microphone.
/// </summary>
public sealed class ToneAudio : IDisposable
{
    private readonly Func<CallAudio?> _call;
    private readonly bool _readPlayout;
    private readonly Thread _thread;
    private volatile bool _stop;
    private double _phase;
    private long _frames;
    private double _heardSum;
    private long _heardSamples;
    private float _heardPeak;

    /// <summary>What was read from the jitter buffer, for a test to keep. Raised on the tone's thread.</summary>
    public event Action<float[], int>? Heard;

    /// <param name="readPlayout">False when the speaker side reads the jitter buffer (a call with
    /// the speaker working but no microphone): then this only sends.</param>
    /// <param name="call">The call's audio to send to and read from: whichever has the microphone now.</param>
    public ToneAudio(Func<CallAudio?> call, bool readPlayout = true)
    {
        _call = call;
        _readPlayout = readPlayout;
        _thread = new Thread(Run) { IsBackground = true, Name = "tone", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        long next = 0;
        while (!_stop)
        {
            var call = _call();
            int rate = call?.CodecRate ?? 0;
            if (call is { Live: true } && rate > 0)
            {
                int n = rate / 50;
                var frame = new float[n];
                for (int i = 0; i < n; i++)
                {
                    long sample = _frames * n + i;
                    bool on = sample % rate < rate / 5;
                    frame[i] = on ? 0.25f * (float)Math.Sin(_phase) : 0f;
                    _phase += 2 * Math.PI * 440 / rate;
                }
                _phase %= 2 * Math.PI;
                call.PushMicrophone(frame);

                if (_readPlayout && call.Playout is { } playout)
                {
                    var heard = new float[n];
                    playout.Read(heard);
                    foreach (var s in heard)
                    {
                        _heardSum += s * s;
                        _heardPeak = Math.Max(_heardPeak, Math.Abs(s));
                    }
                    _heardSamples += n;
                    Heard?.Invoke(heard, rate);
                    if (_heardSamples >= rate * 5)
                    {
                        double rms = Math.Sqrt(_heardSum / _heardSamples);
                        AppLog.Write($"heard: level {Db(rms):0} dBFS, peak {Db(_heardPeak):0} dBFS over the last 5 s");
                        _heardSum = 0;
                        _heardSamples = 0;
                        _heardPeak = 0;
                    }
                }
                _frames++;
            }
            next += 20;
            long wait = next - clock.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep((int)wait);
            else if (wait < -200) next = clock.ElapsedMilliseconds;   // Fell well behind (suspended): carry on from now.
        }
    }

    private static double Db(double level) => level > 0 ? 20 * Math.Log10(level) : -120;

    public void Dispose()
    {
        _stop = true;
    }
}
