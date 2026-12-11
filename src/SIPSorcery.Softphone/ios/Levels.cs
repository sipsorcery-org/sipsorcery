using System.Numerics;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// One way of a call's audio, for the page's level bars: the last 512 samples, and the bars
/// worked out from them as the page works them out from a WebAudio analyser on the desktop
/// (levels.js: <c>fftSize</c> 512, smoothing 0.5, -90 to -25 dB, 28 bands from 100 Hz to 6 kHz),
/// so they look the same. Written by the audio threads (cheap: a copy), read a dozen times a
/// second by <see cref="IosHost"/> while the page is on screen.
/// </summary>
public sealed class LevelTap
{
    private const int Size = 512;
    private const int Bands = 28;
    private const double MinDb = -90, MaxDb = -25, Smoothing = 0.5;

    private readonly object _lock = new();
    private readonly float[] _ring = new float[Size];
    private int _write;
    // The analyser's state and scratch, used only by the reader.
    private readonly double[] _smoothed = new double[Size / 2];
    private readonly Complex[] _fft = new Complex[Size];
    private readonly byte[] _bins = new byte[Size / 2];

    private static readonly double[] Window = Enumerable.Range(0, Size)
        .Select(n => 0.42 - 0.5 * Math.Cos(2 * Math.PI * n / Size) + 0.08 * Math.Cos(4 * Math.PI * n / Size)).ToArray();

    /// <summary>True while someone's reading: until then, writing does nothing.</summary>
    public volatile bool On;

    public void Write(ReadOnlySpan<float> samples)
    {
        if (!On) return;
        lock (_lock)
        {
            foreach (var s in samples)
            {
                _ring[_write] = s;
                _write = (_write + 1) % Size;
            }
        }
    }

    /// <summary>Silence (muted): the bars fall as the page's would with the track disabled.</summary>
    public void WriteSilence(int count)
    {
        if (!On) return;
        lock (_lock)
        {
            for (int i = 0; i < count; i++)
            {
                _ring[_write] = 0;
                _write = (_write + 1) % Size;
            }
        }
    }

    /// <summary>The 28 bars, 0 to 100, for audio at <paramref name="sampleRate"/>.</summary>
    public int[] Bars(int sampleRate)
    {
        lock (_lock)
        {
            for (int i = 0; i < Size; i++) _fft[i] = new Complex(_ring[(_write + i) % Size] * Window[i], 0);
        }
        Fft(_fft);
        for (int k = 0; k < Size / 2; k++)
        {
            double magnitude = _fft[k].Magnitude / Size;
            _smoothed[k] = Smoothing * _smoothed[k] + (1 - Smoothing) * magnitude;
            double db = _smoothed[k] > 0 ? 20 * Math.Log10(_smoothed[k]) : double.NegativeInfinity;
            _bins[k] = (byte)Math.Clamp(Math.Floor(255 / (MaxDb - MinDb) * (db - MinDb)), 0, 255);
        }

        var bars = new int[Bands];
        double binHz = (double)sampleRate / Size, lo = 100 / binHz, hi = 6000 / binHz;
        for (int b = 0; b < Bands; b++)
        {
            int from = (int)Math.Floor(lo * Math.Pow(hi / lo, (double)b / Bands));
            int to = Math.Max(from + 1, (int)Math.Floor(lo * Math.Pow(hi / lo, (double)(b + 1) / Bands)));
            int peak = 0;
            for (int i = from; i < to && i < _bins.Length; i++) peak = Math.Max(peak, _bins[i]);
            bars[b] = (int)Math.Round(100 * Math.Max(0, (peak / 255.0 - 0.12) / 0.88));
        }
        return bars;
    }

    // In place, radix 2.
    private static void Fft(Complex[] a)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (int k = 0; k < len / 2; k++)
                {
                    var u = a[i + k];
                    var v = a[i + k + len / 2] * w;
                    a[i + k] = u + v;
                    a[i + k + len / 2] = u - v;
                    w *= step;
                }
            }
        }
    }
}
