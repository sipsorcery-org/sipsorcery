namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Changes the sample rate of a stream of mono audio: the microphone's (48 kHz on most iPhones,
/// 16 or 8 kHz on a Bluetooth headset) down to the codec's, and the codec's up to the rate the
/// speaker side plays at. A polyphase windowed-sinc filter for the exact ratio of the two rates,
/// so there's no drift and little aliasing (unlike the library's linear <c>PcmResampler</c>,
/// which is fine for a codec that cuts at 4 kHz but lets 48 kHz content fold into G.722's band).
/// It keeps its history between calls, so a stream can be fed in pieces of any length.
/// </summary>
/// <remarks>Not thread-safe: one feeder at a time. It allocates only when fed more than it has room for.</remarks>
public sealed class Resampler
{
    private const int ZeroCrossings = 10;      // Each side of the filter's centre, at the lower of the two rates.
    private const double Rolloff = 0.92;       // The passband, as a fraction of the lower rate's Nyquist frequency.
    private const double KaiserBeta = 8.0;     // About 80 dB down in the stopband.

    private readonly int _l, _m, _taps;
    private readonly float[]? _bank;           // _l phases of _taps coefficients each.
    private float[] _buf;                      // Input from absolute index _bufStart on.
    private long _bufStart;
    private int _bufLen;
    private long _n;                           // The input index of the next output's newest sample.
    private int _p;                            // Its phase, 0.._l-1.

    public int InRate { get; }
    public int OutRate { get; }

    public Resampler(int inRate, int outRate)
    {
        if (inRate <= 0 || outRate <= 0) throw new ArgumentOutOfRangeException(nameof(inRate));
        InRate = inRate;
        OutRate = outRate;
        int g = Gcd(inRate, outRate);
        _l = outRate / g;
        _m = inRate / g;
        if (_l > 2048) throw new ArgumentException($"Resampling {inRate} to {outRate} Hz needs {_l} filter phases: too many.");

        // Taps per phase: enough for ZeroCrossings each side at the lower rate.
        _taps = _l == _m ? 1 : (int)Math.Ceiling(2.0 * ZeroCrossings * Math.Max(1.0, (double)_m / _l) / Rolloff);
        if (_l != _m) _bank = Design(_l, _m, _taps);

        // The history starts as silence: _taps - 1 zeros before the first input sample.
        _buf = new float[Math.Max(1024, _taps * 2)];
        _bufStart = -(_taps - 1);
        _bufLen = _taps - 1;
    }

    /// <summary>The most output a call with <paramref name="inputLength"/> samples can give.</summary>
    public int MaxOutput(int inputLength) => (int)((long)(inputLength + 1) * _l / _m) + 2;

    /// <summary>
    /// Feeds <paramref name="input"/> and writes what output it makes to <paramref name="output"/>,
    /// returning how many samples that was. Output that doesn't fit stays for the next call.
    /// </summary>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        if (_bank == null)
        {
            // The same rate: a copy (only what fits; this path isn't used with too small an output).
            int n = Math.Min(input.Length, output.Length);
            input[..n].CopyTo(output);
            return n;
        }

        Append(input);
        int count = 0;
        long last = _bufStart + _bufLen - 1;
        while (_n <= last && count < output.Length)
        {
            int baseIndex = (int)(_n - _bufStart);
            var coeffs = _bank.AsSpan(_p * _taps, _taps);
            float acc = 0;
            for (int k = 0; k < coeffs.Length; k++) acc += coeffs[k] * _buf[baseIndex - k];
            output[count++] = acc;
            _p += _m;
            _n += _p / _l;
            _p %= _l;
        }
        Compact();
        return count;
    }

    private void Append(ReadOnlySpan<float> input)
    {
        if (_bufLen + input.Length > _buf.Length)
        {
            var bigger = new float[Math.Max(_buf.Length * 2, _bufLen + input.Length)];
            Array.Copy(_buf, bigger, _bufLen);
            _buf = bigger;
        }
        input.CopyTo(_buf.AsSpan(_bufLen));
        _bufLen += input.Length;
    }

    // Drops input older than the next output needs.
    private void Compact()
    {
        long keepFrom = _n - (_taps - 1);
        int drop = (int)Math.Clamp(keepFrom - _bufStart, 0, _bufLen);
        if (drop == 0) return;
        Array.Copy(_buf, drop, _buf, 0, _bufLen - drop);
        _bufLen -= drop;
        _bufStart += drop;
    }

    // The low-pass prototype at L times the input rate, cut at the lower rate's Nyquist (less the
    // rolloff), split into L phases. Each phase is scaled to sum to 1, so a constant level stays
    // constant whatever the phase.
    private static float[] Design(int l, int m, int taps)
    {
        int n = l * taps;
        double fc = 0.5 * Rolloff / Math.Max(l, m);      // Cycles per prototype sample.
        double centre = (n - 1) / 2.0;
        double i0Beta = BesselI0(KaiserBeta);
        var h = new double[n];
        for (int i = 0; i < n; i++)
        {
            double t = i - centre;
            double sinc = t == 0 ? 2 * fc : Math.Sin(2 * Math.PI * fc * t) / (Math.PI * t);
            double r = 2.0 * i / (n - 1) - 1.0;
            double w = BesselI0(KaiserBeta * Math.Sqrt(Math.Max(0, 1 - r * r))) / i0Beta;
            h[i] = sinc * w;
        }
        var bank = new float[l * taps];
        for (int p = 0; p < l; p++)
        {
            double sum = 0;
            for (int k = 0; k < taps; k++) sum += h[p + k * l];
            for (int k = 0; k < taps; k++) bank[p * taps + k] = (float)(h[p + k * l] / sum);
        }
        return bank;
    }

    private static double BesselI0(double x)
    {
        double sum = 1, term = 1, q = x * x / 4;
        for (int k = 1; k < 50; k++)
        {
            term *= q / (k * k);
            sum += term;
            if (term < 1e-12 * sum) break;
        }
        return sum;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
