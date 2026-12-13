using System.Diagnostics;
using System.Net;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// A connected call's audio, done here rather than in the page: the microphone in, encoded and
/// sent a packet at a time (<see cref="PushMicrophone"/>, any length, at <see cref="CodecRate"/>),
/// and what arrives decoded into <see cref="Playout"/>, a jitter buffer at the codec's rate, for
/// <see cref="AudioIO"/>'s speaker side to read. On the call's media session, which the shared
/// <see cref="Phone"/> made and signals; one per <see cref="NativeCallMedia"/>.
/// </summary>
/// <remarks>
/// <para>Opus (<see cref="OpusAudio"/>) at 16 kHz with packets of 20 ms, or 40 or 60 ms while the
/// far end's reports (<see cref="OnTheirReport"/>) show trouble; G.722 and G.711 20 ms at a time
/// with the library's codecs. Packets go out at timestamps kept here, so the packet time can change
/// and a packet dropped on purpose (<see cref="SimulatedLossPercent"/>) leaves a real gap.</para>
/// <para>Phase 1's <c>SipCall</c> did this and the SIP; the SIP is now the shared Phone's.
/// Nothing here is iOS-specific.</para>
/// </remarks>
public sealed class CallAudio : IDisposable
{
    private const int FrameMs = 20;

    private readonly RTPSession _rtp;
    private readonly AudioEncoder? _codec;
    private readonly OpusAudio? _opus;
    private readonly object _sendLock = new(), _receiveLock = new();
    private short[] _frame;
    private readonly byte[] _packet = new byte[1500];
    private readonly Timer _statsTimer;
    private readonly int _theirOtherPayloadType;   // Another number they may send it with (NativeCallMedia), or -1.
    private float[] _fifo = new float[4096];
    private int _fifoLen;
    private uint _ts;                         // The next packet's RTP timestamp.
    private long _sentPackets, _sendErrors, _otherPayloads, _droppedOnPurpose;
    private int _decodeErrors;
    private volatile bool _live = true;

    /// <summary>The codec we send, as agreed (the far end's payload type and fmtp).</summary>
    public AudioFormat Format { get; }

    /// <summary>The sample rate of the codec's audio: 8,000 for G.711, 16,000 for G.722 and Opus.</summary>
    public int CodecRate { get; }

    /// <summary>The packet time we send now, in ms: 20, or 40 or 60 for Opus in trouble.</summary>
    public int PacketMs => _opus?.PacketMs ?? FrameMs;

    /// <summary>The call's Opus, or null for G.722 and G.711.</summary>
    public OpusAudio? Opus => _opus;

    /// <summary>
    /// Drops this percentage of the packets we'd send, at random, each still using up its
    /// sequence number so the far end counts it lost (the diagnostics' loss slider, and testing).
    /// </summary>
    public int SimulatedLossPercent { get; set; }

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

    /// <param name="format">The codec we send, as agreed.</param>
    /// <param name="theirOtherPayloadType">Another payload type they may send it with: the number
    /// our offer gave it, when their answer gave it another. -1 for none.</param>
    public CallAudio(RTPSession rtp, AudioFormat format, int theirOtherPayloadType = -1)
    {
        _rtp = rtp;
        Format = format;
        if (format.Codec == AudioCodecsEnum.OPUS)
        {
            _opus = new OpusAudio(format);
            CodecRate = OpusAudio.Rate;
        }
        else
        {
            _codec = new AudioEncoder();
            CodecRate = format.ClockRate;
        }
        _theirOtherPayloadType = theirOtherPayloadType;
        Srtp = rtp.AudioStream.IsSecurityContextReady();
        if (Srtp) TimeSrtp(rtp.AudioStream.GetSecurityContext());
        Received = new RtpStats(format.RtpClockRate);
        Playout = new JitterBuffer(CodecRate, format.RtpClockRate);
        _frame = new short[CodecRate * PacketMs / 1000];
        // Carry on from the session's last packet: its media is made again when video's added.
        _ts = rtp.AudioStream.LocalTrack?.Timestamp ?? 0;
        rtp.OnRtpPacketReceived += OnRtpPacket;
        AppLog.Write($"audio: {format.FormatName}/{format.ClockRate} (payload type {format.FormatID}" +
            $"{(_theirOtherPayloadType >= 0 ? $", or {_theirOtherPayloadType} as our offer had it" : "")}), " +
            $"{(Srtp ? "SRTP" : "plain RTP, not encrypted")}, RTP to {rtp.AudioStream.DestinationEndPoint}" +
            (_opus != null ? $"; opus {_opus.Describe()}; theirs asks for \"{_opus.TheirParameters}\"" : ""));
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

    /// <summary>Microphone audio at <see cref="CodecRate"/>, any amount; sent <see cref="PacketMs"/> to a packet.</summary>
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

            while (true)
            {
                // The packet time can change between packets (Opus, after a report).
                int packetMs = PacketMs;
                int n = CodecRate * packetMs / 1000;
                if (_fifoLen < n) break;
                if (_frame.Length != n) _frame = new short[n];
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
                uint ts = _ts;
                uint duration = (uint)(Format.RtpClockRate * packetMs / 1000);
                _ts += duration;
                try
                {
                    ArraySegment<byte> payload = _opus != null
                        ? new(_packet, 0, _opus.Encode(_frame, _packet))
                        : new(_codec!.EncodeAudio(_frame, Format));
                    long sending = Stopwatch.GetTimestamp();
                    Steps.Encode.Since(encoding);
                    if (SimulatedLossPercent > 0 && Random.Shared.Next(100) < SimulatedLossPercent)
                    {
                        // Lost on purpose: its sequence number goes, so they see the gap.
                        _rtp.AudioStream.LocalTrack?.GetNextSeqNum();
                        _droppedOnPurpose++;
                        continue;
                    }
                    _rtp.AudioStream.SendAudioAt(ts, duration, payload);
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

    /// <summary>
    /// The far end's RTCP report about our audio: the loss since their last report, in percent,
    /// and the round trip, if they echo our sender reports. Opus changes its packet time and
    /// bitrate on it (<see cref="OpusSendAdapter"/>), and the expected loss its FEC is for.
    /// </summary>
    public void OnTheirReport(double lossPercent, double? roundTripMs)
    {
        if (_opus == null) return;
        string change;
        bool changed;
        lock (_sendLock)
        {
            if (!_live) return;
            changed = _opus.OnReport(lossPercent, roundTripMs, Environment.TickCount64, out change);
        }
        if (changed) AppLog.Write($"opus: {change}");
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
        if (h.PayloadType != Format.FormatID && h.PayloadType != _theirOtherPayloadType)
        {
            // DTMF events, or another of the codecs we offered than the one we send.
            _otherPayloads++;
            return;
        }
        try
        {
            if (_opus != null)
            {
                lock (_receiveLock)
                {
                    if (!_live) return;
                    long decoding = Stopwatch.GetTimestamp();
                    _opus.Receive(h.SyncSource, h.SequenceNumber, h.Timestamp, packet.Payload, _write ??= Write);
                    Steps.Decode.Since(decoding);
                }
                return;
            }
            long start = Stopwatch.GetTimestamp();
            var pcm = _codec!.DecodeAudio(packet.Payload, Format);
            Span<float> f = pcm.Length <= 1024 ? stackalloc float[pcm.Length] : new float[pcm.Length];
            for (int i = 0; i < pcm.Length; i++) f[i] = pcm[i] / 32768f;
            long writing = Stopwatch.GetTimestamp();
            Steps.Decode.Since(start);
            Write(h.SyncSource, h.Timestamp, f, false);
            Steps.JitterWrite.Since(writing);
        }
        catch (Exception ex)
        {
            if (_decodeErrors++ < 5) AppLog.Write($"rtp: decode failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private OpusAudio.PcmWriter? _write;

    // Decoded audio into the jitter buffer, and the level bars.
    private void Write(uint ssrc, uint timestamp, ReadOnlySpan<float> pcm, bool recovered)
    {
        Playout.Write(ssrc, timestamp, pcm, recovered);
        Heard.Write(pcm);
    }

    /// <summary>Sent and received counts, loss, jitter and the jitter buffer, every 5 s and at the end.</summary>
    public void LogStats()
    {
        var r = Received;
        AppLog.Write($"rtp: sent {_sentPackets}{(_droppedOnPurpose > 0 ? $" ({_droppedOnPurpose} more dropped on purpose)" : "")}, " +
            $"received {r.Packets} ({r.Lost} lost, {r.OutOfOrder} out of order, " +
            $"jitter {r.JitterMs:0.0} ms, longest gap {r.TakeMaxGapMs():0} ms){(_otherPayloads > 0 ? $", {_otherPayloads} other payloads" : "")}");
        if (_opus is { } opus)
        {
            string received;
            lock (_receiveLock) received = opus.DescribeReceived();
            string sending;
            lock (_sendLock) sending = opus.Describe();
            AppLog.Write($"opus: sending {sending}{(received.Length > 0 ? $"; {received}" : "")}");
        }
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
        lock (_sendLock)
        {
            lock (_receiveLock)
            {
                _codec?.Dispose();
                _opus?.Dispose();
            }
        }
    }
}
