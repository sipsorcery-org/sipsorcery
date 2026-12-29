using System.Diagnostics;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.Softphone.Plugins;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone;

/// <summary>
/// A call a plugin has: its SIP audio decoded for the plugin, and the plugin's audio encoded
/// and sent on the call. The one place the app decodes or encodes anything: calls you're on
/// pass through <see cref="MediaRelay"/> to the page as they are.
///
/// Both ways it's 16-bit mono PCM at the call's codec's rate (<see cref="SampleRate"/>: 8 kHz
/// for G.711, 16 kHz for G.722, 48 kHz for Opus); what the far end sends in another of the
/// codecs agreed is resampled to it. Ours goes out on a clock of its own, a 20 ms frame every 20
/// ms, silence when the plugin has nothing to say, so the far end's jitter buffer and any NAT
/// on the way see a steady stream. Its sequence numbers and timestamps are the call's
/// (<see cref="MediaRelay.SipAudioOutOf"/>), so taking the call over carries straight on.
///
/// Video, when the call has it (<see cref="VideoCodec"/>), isn't decoded or encoded: the
/// plugin's encoded frames go out as they come, packetised for RTP, on the call's timeline
/// (<see cref="MediaRelay.SipVideoOutOf"/>), and the far end's go to the plugin as they're put
/// back together. Keyframe requests are passed on both ways.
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

    // Video: the shift from the plugin's timestamps onto the call's, set by its first frame; the
    // SSRC their video last came from (for keyframe requests); and when one was last asked for
    // because the plugin fell behind reading their video.
    private readonly MediaRelay.SipVideoOut _videoOut;
    private uint _videoTsShift, _theirVideoSsrc;
    private bool _videoShiftSet;
    private long _videoIn, _videoSent, _videoDropped, _keyframesAsked, _keyframesWanted, _lastDropKeyframe;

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

        _videoOut = MediaRelay.SipVideoOutOf(sip);
        // Video only in a codec the plugin said it sends (the session was made with only those).
        if (MediaRelay.HasNegotiatedVideo(sip) && MediaRelay.Negotiated(sip.VideoStream) is { } video)
            VideoCodec = PluginProtocol.VideoCodecs.Known([video.Name()]).Intersect(link.VideoCodecs).FirstOrDefault();
        if (VideoCodec != null)
        {
            sip.OnVideoFrameReceived += OnSipVideo;
            sip.OnRtpPacketReceived += OnSipRtp;
            sip.OnReceiveReport += OnSipReport;
            if (sip is RTCPeerConnection pc) pc.onconnectionstatechange += OnSipConnectionState;
            link.Video += OnPluginVideo;
            link.KeyframeAsked += OnKeyframeAsked;
        }
    }

    /// <summary>The rate of the PCM both ways: the codec we send.</summary>
    public int SampleRate => _sendFormat.ClockRate;
    public string Codec => _sendFormat.FormatName;
    /// <summary>The video codec agreed, one the plugin sends (see <see cref="PluginProtocol.VideoCodecs"/>); null if the call has no video.</summary>
    public string? VideoCodec { get; }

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

    /// <summary>
    /// One of the plugin's encoded frames: out on the call as it comes, its timestamp moved onto
    /// the call's (carrying on from any video sent before it, see <see cref="MediaRelay.SipVideoOut"/>).
    /// Frames before a WebRTC leg is up are dropped; the plugin's asked for a keyframe once it is.
    /// </summary>
    private void OnPluginVideo(uint ts, byte[] frame)
    {
        if (_disposed || !SipReady) return;
        uint rtpTs;
        lock (_videoOut)
        {
            if (!_videoShiftSet)
            {
                // Nothing sent before: a random start, as a new stream's.
                _videoTsShift = _videoOut.Sent ? _videoOut.ShiftFor(ts) : (uint)Random.Shared.Next() - ts;
                _videoShiftSet = true;
            }
            rtpTs = ts + _videoTsShift;
            _videoOut.Sending(rtpTs);
        }
        try
        {
            _sip.SendVideoAt(rtpTs, frame);
            if (++_videoSent == 1) _log($"plugin call {_link.CallId}: first video from {_link.Name} ({VideoCodec}, {frame.Length} bytes)");
        }
        catch (Exception ex)
        {
            if (_videoSent == 0) _log($"plugin call {_link.CallId}: couldn't send {_link.Name}'s video: {ex.Message}");
        }
    }

    /// <summary>
    /// One of the far end's video frames, put back together: to the plugin as it is. If the
    /// plugin's behind and it's dropped, those after it can't be decoded, so the far end's asked
    /// for a keyframe (once a second at most, while the plugin catches up).
    /// </summary>
    private void OnSipVideo(System.Net.IPEndPoint from, uint ts, byte[] frame, VideoFormat format)
    {
        if (_disposed || frame.Length == 0) return;
        if (_link.SendVideo(ts, frame)) { _videoIn++; return; }
        _videoDropped++;
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastDropKeyframe) < 1000) return;
        Interlocked.Exchange(ref _lastDropKeyframe, now);
        MediaRelay.RequestKeyframe(_sip, _theirVideoSsrc);
    }

    /// <summary>Their video from a new source (or the first of it): ask it for a keyframe, so the plugin can start decoding.</summary>
    private void OnSipRtp(System.Net.IPEndPoint from, SDPMediaTypesEnum kind, RTPPacket pkt)
    {
        if (_disposed || kind != SDPMediaTypesEnum.video || pkt.Header.SyncSource == _theirVideoSsrc) return;
        _theirVideoSsrc = pkt.Header.SyncSource;
        if (SipReady) MediaRelay.RequestKeyframe(_sip, _theirVideoSsrc);
    }

    /// <summary>
    /// A keyframe request from the far end (a PLI or FIR, about our video) goes to the plugin. A
    /// WebRTC leg bundles audio and video, so it can arrive under either kind.
    /// </summary>
    private void OnSipReport(System.Net.IPEndPoint from, SDPMediaTypesEnum kind, RTCPCompoundPacket report)
    {
        if (_disposed || (kind != SDPMediaTypesEnum.video && _sip is not RTCPeerConnection)) return;
        if (!MediaRelay.WantsKeyframe(report, _sip.VideoLocalTrack?.Ssrc)) return;
        _keyframesWanted++;
        _link.KeyframeWanted();
    }

    /// <summary>The plugin wants a keyframe of their video.</summary>
    private void OnKeyframeAsked()
    {
        if (_disposed || !SipReady) return;
        _keyframesAsked++;
        MediaRelay.RequestKeyframe(_sip, _theirVideoSsrc);
    }

    /// <summary>
    /// A WebRTC leg is up: the plugin's video sent before it was dropped, so the plugin's asked
    /// for a keyframe, and their video for one too.
    /// </summary>
    private void OnSipConnectionState(RTCPeerConnectionState state)
    {
        if (_disposed || state != RTCPeerConnectionState.connected) return;
        _link.KeyframeWanted();
        MediaRelay.RequestKeyframe(_sip, _theirVideoSsrc);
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
                // RFC 4568 section 6.4: below 2^15, so it cannot wrap before an SRTP receiver has accepted a packet.
                seq = (ushort)Random.Shared.Next(1 << 15);
                ts = (uint)Random.Shared.Next();
            }
            if (!_firstSent) { marker = 1; _firstSent = true; }
            (_out.Seq, _out.Ts, _out.TsStep, _out.Sent) = (seq, ts, step, true);
        }
        _sip.SendRtpRaw(SDPMediaTypesEnum.audio, payload, ts, marker, _payloadType, seq);
        if (++_framesOut % 500 == 0) _log($"plugin call {_link.CallId}: audio to {_link.Name} {_framesIn} frames, from it {_framesOut} sent" +
            (VideoCodec == null ? "" : $"; video to it {_videoIn} frames ({_videoDropped} dropped), from it {_videoSent} sent; keyframe requests from them {_keyframesWanted}, from it {_keyframesAsked}"));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sip.OnAudioFrameReceived -= OnSipAudio;
        _link.Audio -= OnPluginAudio;
        if (VideoCodec != null)
        {
            _sip.OnVideoFrameReceived -= OnSipVideo;
            _sip.OnRtpPacketReceived -= OnSipRtp;
            _sip.OnReceiveReport -= OnSipReport;
            if (_sip is RTCPeerConnection pc) pc.onconnectionstatechange -= OnSipConnectionState;
            _link.Video -= OnPluginVideo;
            _link.KeyframeAsked -= OnKeyframeAsked;
        }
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
