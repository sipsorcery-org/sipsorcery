using System.Diagnostics;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone;

/// <summary>
/// A call a plugin has: its SIP audio decoded for the plugin, and the plugin's audio encoded
/// and sent on the call. The one place the app decodes or encodes anything: calls you're on
/// pass through <see cref="MediaRelay"/> to the page as they are. Audio only.
///
/// Both ways it's 16-bit mono PCM at the call's codec's rate (<see cref="SampleRate"/>: 8 kHz
/// for G.711, 16 kHz for G.722, 48 kHz for Opus); what the far end sends in another of the
/// codecs agreed is resampled to it. Ours goes out on a clock of its own, a 20 ms frame every 20
/// ms, silence when the plugin has nothing to say, so the far end's jitter buffer and any NAT
/// on the way see a steady stream. Its sequence numbers and timestamps are the call's
/// (<see cref="MediaRelay.SipAudioOutOf"/>), so taking the call over carries straight on.
/// </summary>
public sealed class PluginMedia : IDisposable
{
    private readonly RTPSession _sip;
    private readonly PluginCallLink _link;
    private readonly Action<string> _log;
    private readonly AudioEncoder _encoder = new(includeOpus: true);
    private readonly AudioEncoder _decoder = new(includeOpus: true);
    private readonly AudioFormat _sendFormat;
    private readonly int _payloadType;
    private readonly MediaRelay.SipAudioOut _out;
    private readonly PcmClock _clock;
    private bool _firstSent, _decodeFailing, _disposed;
    private long _framesIn, _framesOut;

    public PluginMedia(RTPSession sip, PluginCallLink link, Action<string> log)
    {
        _sip = sip;
        _link = link;
        _log = log;
        var negotiated = sip.AudioStream.GetSendingFormat();
        _sendFormat = negotiated.ToAudioFormat();
        _payloadType = negotiated.ID;
        _out = MediaRelay.SipAudioOutOf(sip);
        _clock = new PcmClock(_sendFormat.ClockRate, SendFrame);
        sip.OnAudioFrameReceived += OnSipAudio;
        link.Audio += OnPluginAudio;
    }

    /// <summary>The rate of the PCM both ways: the codec we send.</summary>
    public int SampleRate => _sendFormat.ClockRate;
    public string Codec => _sendFormat.FormatName;

    public void Start() => _clock.Start();

    /// <summary>
    /// The SIP side can carry media: always for plain RTP, and once ICE and DTLS are done for a
    /// WebRTC leg (a browser phone).
    /// </summary>
    private bool SipReady => !_sip.IsClosed && (_sip is not RTCPeerConnection p || p.connectionState == RTCPeerConnectionState.connected);

    private void OnSipAudio(EncodedAudioFrame frame)
    {
        if (_disposed || frame.EncodedAudio is not { Length: > 0 } encoded) return;
        short[] pcm;
        try
        {
            pcm = _decoder.DecodeAudio(encoded, frame.AudioFormat);
            if (frame.AudioFormat.ClockRate != SampleRate) pcm = PcmResampler.Resample(pcm, frame.AudioFormat.ClockRate, SampleRate);
            _decodeFailing = false;
        }
        catch (Exception ex)
        {
            if (!_decodeFailing) _log($"plugin call {_link.CallId}: couldn't decode their {frame.AudioFormat.FormatName} audio: {ex.Message}");
            _decodeFailing = true;
            return;
        }
        if (pcm.Length > 0 && _link.SendAudio(pcm, SampleRate)) _framesIn++;
    }

    private void OnPluginAudio(short[] pcm, int rate)
    {
        if (_disposed || pcm.Length == 0) return;
        if (rate != SampleRate && rate > 0) pcm = PcmResampler.Resample(pcm, rate, SampleRate);
        _clock.Write(pcm);
    }

    private void SendFrame(short[] pcm)
    {
        if (_disposed || !SipReady) return;
        byte[] payload = _encoder.EncodeAudio(pcm, _sendFormat);
        uint step = (uint)((long)pcm.Length * _sendFormat.RtpClockRate / _sendFormat.ClockRate);
        ushort seq;
        uint ts;
        int marker = 0;
        lock (_out)
        {
            if (_out.Sent)
            {
                seq = (ushort)(_out.Seq + 1);
                ts = _out.Ts + step;
            }
            else
            {
                seq = (ushort)Random.Shared.Next(ushort.MaxValue);
                ts = (uint)Random.Shared.Next();
            }
            if (!_firstSent) { marker = 1; _firstSent = true; }
            (_out.Seq, _out.Ts, _out.TsStep, _out.Sent) = (seq, ts, step, true);
        }
        _sip.SendRtpRaw(SDPMediaTypesEnum.audio, payload, ts, marker, _payloadType, seq);
        if (++_framesOut % 500 == 0) _log($"plugin call {_link.CallId}: audio to {_link.Name} {_framesIn} frames, from it {_framesOut} sent");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sip.OnAudioFrameReceived -= OnSipAudio;
        _link.Audio -= OnPluginAudio;
        _clock.Dispose();
        _encoder.Dispose();
        _decoder.Dispose();
    }

    /// <summary>
    /// Sends a 20 ms frame every 20 ms on a thread of its own: the plugin's audio when it has
    /// sent some, silence when not. The plugin sends in real time, a little ahead; at most
    /// <see cref="MaxQueuedMs"/> is kept, and the oldest dropped beyond that, so a plugin that
    /// sends too fast can't build up a delay.
    /// </summary>
    private sealed class PcmClock : IDisposable
    {
        private const int FrameMs = 20;
        private const int MaxQueuedMs = 200;
        private const int MaxCatchUpFrames = 5;

        private readonly object _lock = new();
        private readonly Action<short[]> _send;
        private readonly short[] _ring;
        private readonly int _frameSamples;
        private readonly ManualResetEventSlim _stop = new(false);
        private int _head, _count;
        private long _framesSent;
        private Thread? _thread;

        public PcmClock(int rateHz, Action<short[]> send)
        {
            _send = send;
            _frameSamples = rateHz * FrameMs / 1000;
            _ring = new short[rateHz * MaxQueuedMs / 1000];
        }

        public void Write(ReadOnlySpan<short> pcm)
        {
            lock (_lock)
            {
                int capacity = _ring.Length;
                if (pcm.Length > capacity) pcm = pcm[^capacity..];
                int overflow = _count + pcm.Length - capacity;
                if (overflow > 0) { _head = (_head + overflow) % capacity; _count -= overflow; }
                int tail = (_head + _count) % capacity;
                int first = Math.Min(pcm.Length, capacity - tail);
                pcm[..first].CopyTo(_ring.AsSpan(tail));
                pcm[first..].CopyTo(_ring);
                _count += pcm.Length;
            }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_thread != null) return;
                _thread = new Thread(Run) { IsBackground = true, Name = "plugin-audio-clock", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
            }
        }

        private void Run()
        {
            var clock = Stopwatch.StartNew();
            while (!_stop.IsSet)
            {
                long due = clock.ElapsedMilliseconds / FrameMs + 1;
                long behind = due - _framesSent;
                if (behind > MaxCatchUpFrames) { _framesSent = due - MaxCatchUpFrames; behind = MaxCatchUpFrames; }
                for (; behind > 0; behind--)
                {
                    var frame = new short[_frameSamples];
                    lock (_lock)
                    {
                        int take = Math.Min(_count, _frameSamples);
                        int first = Math.Min(take, _ring.Length - _head);
                        _ring.AsSpan(_head, first).CopyTo(frame);
                        _ring.AsSpan(0, take - first).CopyTo(frame.AsSpan(first));
                        _head = (_head + take) % _ring.Length;
                        _count -= take;
                    }
                    _framesSent++;
                    try { _send(frame); } catch { }
                }
                long nextMs = _framesSent * FrameMs;
                _stop.Wait((int)Math.Max(1, nextMs - clock.ElapsedMilliseconds));
            }
        }

        public void Dispose()
        {
            _stop.Set();
            if (_thread != null && _thread != Thread.CurrentThread) _thread.Join(1000);
            _stop.Dispose();
        }
    }
}
