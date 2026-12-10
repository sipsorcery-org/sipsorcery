namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The render callback's reading of one jitter buffer: 10 ms at a time at the codec's rate,
/// resampled to the speaker side's rate, handed out in whatever sizes the I/O asks for.
/// Used on the I/O thread only (<see cref="AudioIO"/>'s render callback), and allocates nothing
/// there.
/// </summary>
public sealed class PlayPath
{
    private readonly Resampler? _up;
    private readonly float[] _chunk;
    private readonly float[] _out;
    private int _outPos, _outLen;

    public JitterBuffer Playout { get; }

    public PlayPath(JitterBuffer playout, int outRate)
    {
        Playout = playout;
        _chunk = new float[playout.SampleRate / 100];
        if (playout.SampleRate != outRate) _up = new Resampler(playout.SampleRate, outRate);
        _out = new float[_up?.MaxOutput(_chunk.Length) ?? _chunk.Length];
    }

    public void Fill(Span<float> output)
    {
        int written = 0, refills = 0;
        while (written < output.Length)
        {
            if (_outPos >= _outLen)
            {
                if (++refills > 100)
                {
                    output[written..].Clear();
                    return;
                }
                Playout.Read(_chunk);
                if (_up == null)
                {
                    _chunk.CopyTo(_out, 0);
                    _outLen = _chunk.Length;
                }
                else _outLen = _up.Process(_chunk, _out);
                _outPos = 0;
                continue;
            }
            int take = Math.Min(output.Length - written, _outLen - _outPos);
            _out.AsSpan(_outPos, take).CopyTo(output[written..]);
            _outPos += take;
            written += take;
        }
    }
}
