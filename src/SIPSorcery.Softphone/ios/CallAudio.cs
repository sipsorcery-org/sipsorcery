using System.Diagnostics;
using System.Net;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// A connected call's audio, done here rather than in the page: the microphone in, encoded and
/// sent 20 ms to a packet (<see cref="PushMicrophone"/>, any length, at <see cref="CodecRate"/>),
/// and what arrives decoded into <see cref="Playout"/>, a jitter buffer at the codec's rate, for
/// <see cref="AudioIO"/>'s speaker side to read. On the call's media session, which the shared
/// <see cref="Phone"/> made and signals; one per <see cref="NativeCallMedia"/>.
/// </summary>
/// <remarks>Phase 1's <c>SipCall</c> did this and the SIP; the SIP is now the shared Phone's.
/// Nothing here is iOS-specific.</remarks>
public sealed class CallAudio : IDisposable
{
    private const int FrameMs = 20;

    private readonly RTPSession _rtp;
    private readonly AudioEncoder _codec = new();
    private readonly object _sendLock = new();
    private readonly short[] _frame;
    private readonly Timer _statsTimer;
    private float[] _fifo = new float[4096];
    private int _fifoLen;
    private long _sentPackets, _sendErrors, _otherPayloads;
    private int _decodeErrors;
    private volatile bool _live = true;

    /// <summary>The codec we send, as agreed.</summary>
    public AudioFormat Format { get; }

    /// <summary>The sample rate of the codec's audio: 8,000 for G.711, 16,000 for G.722.</summary>
    public int CodecRate { get; }

    /// <summary>True when the audio is SRTP (keys agreed in the SDP, or DTLS on a WebRTC call).</summary>
    public bool Srtp { get; }

    /// <summary>The far end's audio, decoded, for the speaker side to read.</summary>
    public JitterBuffer Playout { get; }

    public RtpStats Received { get; }

    /// <summary>Sends silence in place of the microphone.</summary>
    public bool Muted { get; set; }

    /// <summary>What's sent (after mute) and what arrives, for the page's level bars.</summary>
    public LevelTap Sent { get; } = new();
    public LevelTap Heard { get; } = new();

    /// <summary>True until it's disposed (the call's ended, or its media made again).</summary>
    public bool Live => _live;

    public CallAudio(RTPSession rtp, AudioFormat format)
    {
        _rtp = rtp;
        Format = format;
        CodecRate = format.ClockRate;
        Srtp = rtp.AudioStream.IsSecurityContextReady();
        if (Srtp) TimeSrtp(rtp.AudioStream.GetSecurityContext());
        Received = new RtpStats(format.RtpClockRate);
        Playout = new JitterBuffer(CodecRate, format.RtpClockRate);
        _frame = new short[CodecRate * FrameMs / 1000];
        rtp.OnRtpPacketReceived += OnRtpPacket;
        AppLog.Write($"audio: {format.FormatName}/{format.ClockRate} (payload type {format.FormatID}), " +
            $"{(Srtp ? "SRTP" : "plain RTP, not encrypted")}, RTP to {rtp.AudioStream.DestinationEndPoint}");
        _statsTimer = new Timer(_ => LogStats(), null, 5000, 5000);
    }

    // Puts timers round the SRTP context's protect and unprotect, so the readings can say what
    // SRTP costs in a call (Steps.Protect, Steps.Unprotect). The library has no hook for it and
    // won't take a second context, so its delegates are swapped in place (their setters are private).
    private static void TimeSrtp(SecureContext? context)
    {
        if (context == null) return;
        try
        {
            var protect = context.ProtectRtpPacket;
            var unprotect = context.UnprotectRtpPacket;
            if (protect == null || unprotect == null) return;
            ProtectRtpPacket timedProtect = (byte[] payload, int length, out int outputLength) =>
            {
                long start = Stopwatch.GetTimestamp();
                try { return protect(payload, length, out outputLength); }
                finally { Steps.Protect.Since(start); }
            };
            ProtectRtpPacket timedUnprotect = (byte[] payload, int length, out int outputLength) =>
            {
                long start = Stopwatch.GetTimestamp();
                try { return unprotect(payload, length, out outputLength); }
                finally { Steps.Unprotect.Since(start); }
            };
            typeof(SecureContext).GetProperty(nameof(SecureContext.ProtectRtpPacket))!.SetValue(context, timedProtect);
            typeof(SecureContext).GetProperty(nameof(SecureContext.UnprotectRtpPacket))!.SetValue(context, timedUnprotect);
        }
        catch (Exception ex)
        {
            AppLog.Write($"srtp: can't time it ({ex.GetType().Name}: {ex.Message})");
        }
    }

    /// <summary>Microphone audio at <see cref="CodecRate"/>, any amount; sent 20 ms to a packet.</summary>
    public void PushMicrophone(ReadOnlySpan<float> samples) => Push(samples, Muted);

    /// <summary>Music on hold or silence, for a call without the microphone (<see cref="QuietAudio"/>): sent as it is, muted or not.</summary>
    public void PushQuiet(ReadOnlySpan<float> samples) => Push(samples, false);

    private void Push(ReadOnlySpan<float> samples, bool muted)
    {
        lock (_sendLock)
        {
            if (!_live) return;
            if (_fifoLen + samples.Length > _fifo.Length) Array.Resize(ref _fifo, Math.Max(_fifo.Length * 2, _fifoLen + samples.Length));
            samples.CopyTo(_fifo.AsSpan(_fifoLen));
            _fifoLen += samples.Length;

            int n = _frame.Length;
            while (_fifoLen >= n)
            {
                long encoding = Stopwatch.GetTimestamp();
                if (muted) Sent.WriteSilence(n);
                else Sent.Write(_fifo.AsSpan(0, n));
                for (int i = 0; i < n; i++)
                {
                    float f = muted ? 0 : _fifo[i];
                    _frame[i] = (short)Math.Clamp((int)MathF.Round(f * 32767f), short.MinValue, short.MaxValue);
                }
                Array.Copy(_fifo, n, _fifo, 0, _fifoLen - n);
                _fifoLen -= n;
                try
                {
                    var payload = _codec.EncodeAudio(_frame, Format);
                    long sending = Stopwatch.GetTimestamp();
                    Steps.Encode.Since(encoding);
                    _rtp.SendAudio((uint)(Format.RtpClockRate * FrameMs / 1000), payload);
                    Steps.Send.Since(sending);
                    _sentPackets++;
                }
                catch (Exception ex)
                {
                    if (_sendErrors++ < 5) AppLog.Write($"rtp: send failed: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    }

    private void OnRtpPacket(IPEndPoint remote, SDPMediaTypesEnum media, RTPPacket packet)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            Receive(media, packet);
        }
        finally
        {
            Steps.Received.Since(start);
        }
    }

    private void Receive(SDPMediaTypesEnum media, RTPPacket packet)
    {
        if (media != SDPMediaTypesEnum.audio || !_live) return;
        var h = packet.Header;
        Received.Add(h.SyncSource, h.SequenceNumber, h.Timestamp, packet.Payload.Length);
        if (h.PayloadType != Format.FormatID)
        {
            // DTMF events, or another of the codecs we offered than the one we send.
            _otherPayloads++;
            return;
        }
        try
        {
            long decoding = Stopwatch.GetTimestamp();
            var pcm = _codec.DecodeAudio(packet.Payload, Format);
            Span<float> f = pcm.Length <= 1024 ? stackalloc float[pcm.Length] : new float[pcm.Length];
            for (int i = 0; i < pcm.Length; i++) f[i] = pcm[i] / 32768f;
            long writing = Stopwatch.GetTimestamp();
            Steps.Decode.Since(decoding);
            Playout.Write(h.SyncSource, h.Timestamp, f);
            Heard.Write(f);
            Steps.JitterWrite.Since(writing);
        }
        catch (Exception ex)
        {
            if (_decodeErrors++ < 5) AppLog.Write($"rtp: decode failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Sent and received counts, loss, jitter and the jitter buffer, every 5 s and at the end.</summary>
    public void LogStats()
    {
        var r = Received;
        AppLog.Write($"rtp: sent {_sentPackets}, received {r.Packets} ({r.Lost} lost, {r.OutOfOrder} out of order, " +
            $"jitter {r.JitterMs:0.0} ms, longest gap {r.TakeMaxGapMs():0} ms){(_otherPayloads > 0 ? $", {_otherPayloads} other payloads" : "")}");
        var playout = Playout.Describe();
        if (playout.Length > 0) AppLog.Write(playout);
        try
        {
            var srtp = _rtp.AudioStream.SrtpErrors;
            if (srtp.Authentication + srtp.Replay + srtp.Other > 0)
                AppLog.Write($"srtp: {srtp.Authentication} failed authentication, {srtp.Replay} replays, {srtp.Other} other errors");
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_sendLock)
        {
            if (!_live) return;
            _live = false;
        }
        _rtp.OnRtpPacketReceived -= OnRtpPacket;
        _statsTimer.Dispose();
        LogStats();
        lock (_sendLock) _codec.Dispose();
    }
}
