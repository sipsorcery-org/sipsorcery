using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

public enum CallState { Calling, Ringing, Connected, Ended }

/// <summary>How a call ended, as CallKit wants to be told.</summary>
public enum CallEnd { Local, Remote, Unanswered, Failed }

/// <summary>
/// One outgoing audio call, straight to another phone's address with no account (phase 1: the
/// desktop softphone on the same Wi-Fi, which takes direct calls on its SIP port).
/// </summary>
/// <remarks>
/// <para>Each call has its own SIP transport, a dual-mode UDP socket on a port the OS picks,
/// closed when the call ends, so nothing is left open while the app is suspended. The offer is
/// RTP/AVP with SDES keys (SRTP if the far end takes them, as the desktop does, else plain RTP).</para>
/// <para>Audio goes in through <see cref="PushMicrophone"/> (any length, at <see cref="CodecRate"/>),
/// 20 ms to a packet, and comes out of <see cref="Playout"/>, a jitter buffer at the codec's rate.
/// Nothing here is iOS-specific: the Windows test harness runs it as it is.</para>
/// </remarks>
public sealed class SipCall : IDisposable
{
    private const int FrameMs = 20;

    private readonly SIPTransport _transport;
    private readonly SIPUserAgent _ua;
    private readonly RTPSession _rtp;
    private readonly AudioEncoder _codec = new();
    private readonly object _sendLock = new();
    private float[] _fifo = new float[4096];
    private int _fifoLen;
    private short[] _frame = [];
    private Timer? _statsTimer;
    private long _sentPackets, _sendErrors, _otherPayloads;
    private int _decodeErrors;

    public string Destination { get; }
    public CallState State { get; private set; } = CallState.Calling;
    public string? EndReason { get; private set; }
    public CallEnd EndKind { get; private set; }
    public DateTime? ConnectedAt { get; private set; }

    /// <summary>The codec agreed (set once answered).</summary>
    public AudioFormat? Format { get; private set; }
    /// <summary>The sample rate of the codec's audio: 8,000 for G.711, 16,000 for G.722. 0 until answered.</summary>
    public int CodecRate { get; private set; }
    /// <summary>True when the media is SRTP (SDES keys agreed).</summary>
    public bool Srtp { get; private set; }
    /// <summary>The far end's audio, decoded, for the speaker side to read (set once answered).</summary>
    public JitterBuffer? Playout { get; private set; }
    public RtpStats? Received { get; private set; }
    /// <summary>Sends silence in place of the microphone.</summary>
    public bool Muted { get; set; }

    /// <summary>Video was offered (H.264 only: the phone's comes from VideoToolbox).</summary>
    public bool VideoOffered { get; }
    /// <summary>Both ends agreed on video (set once answered).</summary>
    public bool VideoAgreed { get; private set; }
    /// <summary>The call's media session, for the video paths (phase 2, PLAN.md section 7).</summary>
    public RTPSession Rtp => _rtp;

    /// <summary>The H.264 the phone offers: Constrained Baseline, level 3.1 (720p30), as the desktop offers it.</summary>
    public static VideoFormat H264 => new(VideoCodecsEnum.H264, 102, 90000, "packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1");

    // Whether they took video and it can go both ways, as the desktop's MediaRelay decides it.
    private bool HasNegotiatedVideo()
    {
        if (!_rtp.HasVideo || _rtp.VideoLocalTrack is not { StreamStatus: not MediaStreamStatusEnum.Inactive } ||
            !_rtp.VideoStream.HasRtpChannel() ||
            _rtp.RemoteDescription?.Media.Any(m => m.Media == SDPMediaTypesEnum.video && m.Port != 0) != true ||
            _rtp.VideoStream.RemoteTrack is not { StreamStatus: not MediaStreamStatusEnum.Inactive })
            return false;
        try { _rtp.VideoStream.GetSendingFormat(); return true; }
        catch { return false; }
    }

    /// <summary>The state changed, or something worth showing about the call. Raised on library threads.</summary>
    public event Action<SipCall>? Changed;

    /// <summary>
    /// Starts a call to <paramref name="destination"/> (sip:host:port, host:port or host).
    /// Throws if it isn't an address.
    /// </summary>
    public SipCall(string destination, IReadOnlyList<AudioFormat> formats, string callerName, bool video = false)
    {
        VideoOffered = video;
        Destination = Normalise(destination);
        if (!SIPURI.TryParse(Destination, out var uri) || uri == null) throw new ArgumentException($"\"{destination}\" isn't a SIP address");

        LogNetwork(uri);

        _transport = new SIPTransport();
        var channel = new SIPUDPChannel(new IPEndPoint(IPAddress.IPv6Any, 0), useDualMode: true);
        _transport.AddSIPChannel(channel);
        AppLog.Write($"sip: listening on {channel.ListeningSIPEndPoint}");
        _transport.SIPRequestOutTraceEvent += (l, r, req) => Trace("->", r, req.StatusLine, req.ToString());
        _transport.SIPRequestInTraceEvent += (l, r, req) => Trace("<-", r, req.StatusLine, req.ToString());
        _transport.SIPResponseOutTraceEvent += (l, r, resp) => Trace("->", r, resp.ShortDescription, resp.ToString());
        _transport.SIPResponseInTraceEvent += (l, r, resp) => Trace("<-", r, resp.ShortDescription, resp.ToString());

        _rtp = new RTPSession(new RtpSessionConfig { RtpSecureMediaOption = RtpSecureMediaOptionEnum.SdpCryptoBestEffort });
        _rtp.addTrack(new MediaStreamTrack(formats.ToList()));
        if (video)
        {
            _rtp.addTrack(new MediaStreamTrack(new List<VideoFormat> { H264 }));
            _rtp.MaxReconstructedVideoFrameSize = 4 * 1024 * 1024;
        }
        _rtp.OnRtpPacketReceived += OnRtpPacket;
        _rtp.OnTimeout += media => AppLog.Write($"rtp: nothing received on {media} for a while");
        _rtp.OnRtpClosed += reason => AppLog.Write($"rtp: closed ({reason})");
        _rtp.OnRtcpBye += reason => AppLog.Write($"rtp: their RTCP BYE ({reason})");

        _ua = new SIPUserAgent(_transport, null);
        _ua.ClientCallTrying += (_, resp) => AppLog.Write($"call: {resp.StatusCode} {resp.ReasonPhrase}");
        _ua.ClientCallRinging += (_, resp) => SetState(CallState.Ringing);
        _ua.ClientCallFailed += (_, error, resp) => End(resp != null ? $"{resp.StatusCode} {resp.ReasonPhrase}" : error, Failure(resp?.StatusCode));
        _ua.OnCallHungup += _ => End("They hung up", CallEnd.Remote);

        var from = $"\"{callerName.Replace("\"", "")}\" <sip:iphone@softphone.invalid>";
        _descriptor = new SIPCallDescriptor(SIPConstants.SIP_DEFAULT_USERNAME, null, Destination, from, uri.CanonicalAddress,
            null, null, null, SIPCallDirection.Out, SDP.SDP_MIME_CONTENTTYPE, null, null);
    }

    private readonly SIPCallDescriptor _descriptor;

    /// <summary>Places the call and returns once it's answered or has failed.</summary>
    public async Task PlaceAsync()
    {
        AppLog.Write($"call: calling {Destination}");
        bool answered;
        try
        {
            answered = await _ua.Call(_descriptor, _rtp);
        }
        catch (Exception ex)
        {
            AppLog.Write($"call: failed to start: {ex.GetType().Name}: {ex.Message}");
            End($"Couldn't call: {ex.Message}", CallEnd.Failed);
            return;
        }
        if (!answered)
        {
            End(EndReason ?? "Not answered", CallEnd.Unanswered);
            return;
        }
        if (State == CallState.Ended) return;
        OnAnswered();
    }

    private void OnAnswered()
    {
        try
        {
            var sending = _rtp.AudioStream.GetSendingFormat();
            Format = sending.ToAudioFormat();
        }
        catch (Exception ex)
        {
            AppLog.Write($"call: no codec agreed: {ex.Message}");
            Hangup("No codec in common");
            return;
        }
        var format = Format.Value;
        CodecRate = format.ClockRate;
        Srtp = _rtp.AudioStream.IsSecurityContextReady();
        if (Srtp) TimeSrtp(_rtp.AudioStream.GetSecurityContext());
        Received = new RtpStats(format.RtpClockRate);
        Playout = new JitterBuffer(CodecRate, format.RtpClockRate);
        _frame = new short[CodecRate * FrameMs / 1000];
        ConnectedAt = DateTime.Now;
        AppLog.Write($"call: answered: {format.FormatName}/{format.ClockRate} (payload type {format.FormatID}), " +
            $"{(Srtp ? "SRTP (SDES)" : "plain RTP, not encrypted")}, RTP to {_rtp.AudioStream.DestinationEndPoint}");
        if (VideoOffered)
        {
            VideoAgreed = HasNegotiatedVideo();
            AppLog.Write(VideoAgreed
                ? $"call: video agreed: {_rtp.VideoStream.GetSendingFormat().Name()}, {(_rtp.VideoStream.IsSecurityContextReady() ? "SRTP" : "not encrypted")}, " +
                  $"RTP to {_rtp.VideoStream.DestinationEndPoint}"
                : "call: they didn't take video");
        }
        SetState(CallState.Connected);
        _statsTimer = new Timer(_ => LogStats(), null, 5000, 5000);
    }

    // Puts timers round the SRTP context's protect and unprotect, so the readings can say what
    // SRTP costs in a call (Steps.Protect, Steps.Unprotect). The library has no hook for it and
    // won't take a second context, so its delegates are swapped in place (their setters are private).
    private static void TimeSrtp(SecureContext context)
    {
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

    /// <summary>
    /// Microphone audio at <see cref="CodecRate"/>, any amount; sent 20 ms to a packet. Ignored
    /// before the call's answered.
    /// </summary>
    public void PushMicrophone(ReadOnlySpan<float> samples)
    {
        if (State != CallState.Connected || Format is not { } format) return;
        lock (_sendLock)
        {
            if (_fifoLen + samples.Length > _fifo.Length) Array.Resize(ref _fifo, Math.Max(_fifo.Length * 2, _fifoLen + samples.Length));
            samples.CopyTo(_fifo.AsSpan(_fifoLen));
            _fifoLen += samples.Length;

            int n = _frame.Length;
            while (_fifoLen >= n)
            {
                long encoding = Stopwatch.GetTimestamp();
                bool muted = Muted;
                for (int i = 0; i < n; i++)
                {
                    float f = muted ? 0 : _fifo[i];
                    _frame[i] = (short)Math.Clamp((int)MathF.Round(f * 32767f), short.MinValue, short.MaxValue);
                }
                Array.Copy(_fifo, n, _fifo, 0, _fifoLen - n);
                _fifoLen -= n;
                try
                {
                    var payload = _codec.EncodeAudio(_frame, format);
                    long sending = Stopwatch.GetTimestamp();
                    Steps.Encode.Since(encoding);
                    _rtp.SendAudio((uint)(format.RtpClockRate * FrameMs / 1000), payload);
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
        if (media != SDPMediaTypesEnum.audio || Format is not { } format || Playout is not { } playout) return;
        var h = packet.Header;
        Received?.Add(h.SyncSource, h.SequenceNumber, h.Timestamp, packet.Payload.Length);
        if (h.PayloadType != format.FormatID)
        {
            // DTMF events, or another codec than the one agreed.
            _otherPayloads++;
            return;
        }
        try
        {
            long decoding = Stopwatch.GetTimestamp();
            var pcm = _codec.DecodeAudio(packet.Payload, format);
            Span<float> f = pcm.Length <= 1024 ? stackalloc float[pcm.Length] : new float[pcm.Length];
            for (int i = 0; i < pcm.Length; i++) f[i] = pcm[i] / 32768f;
            long writing = Stopwatch.GetTimestamp();
            Steps.Decode.Since(decoding);
            playout.Write(h.SyncSource, h.Timestamp, f);
            Steps.JitterWrite.Since(writing);
        }
        catch (Exception ex)
        {
            if (_decodeErrors++ < 5) AppLog.Write($"rtp: decode failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Ends the call: BYE if it's up, CANCEL if it's still calling.</summary>
    public void Hangup(string reason = "You hung up")
    {
        var was = State;
        if (was == CallState.Ended) return;
        // Ended first: the library raises its hung-up event as it sends the BYE.
        End(reason, CallEnd.Local);
        try
        {
            if (was == CallState.Connected) _ua.Hangup();
            else _ua.Cancel();
        }
        catch (Exception ex)
        {
            AppLog.Write($"call: hanging up: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void End(string reason, CallEnd kind)
    {
        lock (_sendLock)
        {
            if (State == CallState.Ended) return;
            State = CallState.Ended;
            EndReason = reason;
            EndKind = kind;
        }
        _statsTimer?.Dispose();
        var length = ConnectedAt is { } at ? $" after {(DateTime.Now - at):m\\:ss}" : "";
        AppLog.Write($"call: ended{length}: {reason}");
        if (ConnectedAt != null) LogStats();
        Changed?.Invoke(this);
        // Let the BYE or CANCEL go before the socket closes.
        _ = Task.Delay(2000).ContinueWith(_ => Dispose());
    }

    // Busy and declined are the far end's answer; no answer and timeouts are unanswered.
    private static CallEnd Failure(int? status) => status switch
    {
        408 or 480 or 487 => CallEnd.Unanswered,
        486 or 600 or 603 => CallEnd.Remote,
        null => CallEnd.Unanswered,
        _ => CallEnd.Failed,
    };

    private void SetState(CallState state)
    {
        if (State == CallState.Ended || State == state) return;
        State = state;
        AppLog.Write($"call: {state.ToString().ToLowerInvariant()}");
        Changed?.Invoke(this);
    }

    /// <summary>Sent and received counts, loss, jitter and the jitter buffer, every 5 s and at the end.</summary>
    public void LogStats()
    {
        if (Received is not { } r) return;
        var playout = Playout?.Describe() ?? "";
        AppLog.Write($"rtp: sent {_sentPackets}, received {r.Packets} ({r.Lost} lost, {r.OutOfOrder} out of order, " +
            $"jitter {r.JitterMs:0.0} ms, longest gap {r.TakeMaxGapMs():0} ms){(_otherPayloads > 0 ? $", {_otherPayloads} other payloads" : "")}");
        if (playout.Length > 0) AppLog.Write(playout);
        try
        {
            var srtp = _rtp.AudioStream.SrtpErrors;
            if (srtp.Authentication + srtp.Replay + srtp.Other > 0)
                AppLog.Write($"srtp: {srtp.Authentication} failed authentication, {srtp.Replay} replays, {srtp.Other} other errors");
        }
        catch { }
    }

    private static void Trace(string dir, SIPEndPoint remote, string firstLine, string whole)
    {
        AppLog.Write($"sip {dir} {remote} {firstLine}");
        AppLog.Detail($"sip {dir} {remote}\n{whole.TrimEnd()}");
    }

    // What the phone's network looks like from here: its interfaces and the address it'd use.
    private static void LogNetwork(SIPURI uri)
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var addrs = ni.GetIPProperties().UnicastAddresses.Select(a => a.Address)
                    .Where(a => !a.IsIPv6LinkLocal).Select(a => a.ToString()).ToList();
                if (addrs.Count > 0) AppLog.Detail($"net: {ni.Name} ({ni.NetworkInterfaceType}): {string.Join(", ", addrs)}");
            }
            if (IPAddress.TryParse(uri.HostAddress, out var dst))
            {
                var local = SIPSorcery.Sys.NetServices.GetLocalAddressForRemote(dst);
                AppLog.Write($"net: to {dst} from {local?.ToString() ?? "no route"}");
            }
            else AppLog.Write($"net: {uri.HostAddress} is a name; it'll be looked up");
        }
        catch (Exception ex)
        {
            AppLog.Write($"net: couldn't list the interfaces: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>192.168.1.20:5060 or 192.168.1.20 as a SIP URI; a sip: URI as it is.</summary>
    public static string Normalise(string s)
    {
        s = s.Trim();
        if (s.StartsWith("sip:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("sips:", StringComparison.OrdinalIgnoreCase)) return s;
        return "sip:" + s;
    }

    public void Dispose()
    {
        _statsTimer?.Dispose();
        try { _rtp.Close("call ended"); } catch { }
        try { _ua.Dispose(); } catch { }
        try { _transport.Shutdown(); } catch { }
        _codec.Dispose();
    }
}
