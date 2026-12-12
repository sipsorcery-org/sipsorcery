using System.Net;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The iPhone's calls' media: native, not the page's (PLAN.md section 2). The session offers the
/// codecs the phone does itself: G.722 and G.711 for audio (<see cref="CallAudio"/>), and H.264
/// from VideoToolbox for video (<see cref="NativeVideo"/>). The managed OpenH264 port never ships.
/// </summary>
public sealed class NativeMediaFactory : ICallMediaFactory
{
    /// <summary>The H.264 the phone offers: Constrained Baseline, level 3.1 (720p30), as the desktop offers it.</summary>
    public static VideoFormat H264 => new(VideoCodecsEnum.H264, 102, 90000, "packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1");

    /// <summary>G.722 first (wideband, and cheap: PLAN.md section 2), then G.711. Opus waits for Concentus.</summary>
    public static List<AudioFormat> AudioFormats =>
    [
        new(SDPWellKnownMediaFormatsEnum.G722),
        new(SDPWellKnownMediaFormatsEnum.PCMU),
        new(SDPWellKnownMediaFormatsEnum.PCMA),
    ];

    public RTPSession CreateSession(bool offerVideo, bool webRtc, bool srtp, bool requireSrtp, RTCConfiguration? ice)
    {
        RTPSession rtp = webRtc ? new TextPeerConnection(ice) : new RTPSession(new RtpSessionConfig
        {
            RtpSecureMediaOption = requireSrtp ? RtpSecureMediaOptionEnum.SdpCryptoNegotiation
                : srtp ? RtpSecureMediaOptionEnum.SdpCryptoBestEffort : RtpSecureMediaOptionEnum.None,
        });
        rtp.addTrack(new MediaStreamTrack(AudioFormats));
        if (offerVideo) AddVideoTrack(rtp);
        return rtp;
    }

    public void AddVideoTrack(RTPSession rtp)
    {
        if (rtp.HasVideo) return;
        rtp.addTrack(new MediaStreamTrack(new List<VideoFormat> { H264 }));
        rtp.MaxReconstructedVideoFrameSize = 4 * 1024 * 1024;
    }

    public ICallMedia Create(RTPSession rtp, Action<string> log) => new NativeCallMedia(rtp, log);
}

/// <summary>
/// One call's native media, as the shared <see cref="Phone"/> sees it: its audio
/// (<see cref="CallAudio"/>), whether it has video, and the far end's RTCP reports for Call
/// quality. <see cref="CallCenter"/> gives the audio the microphone and speaker, and the video
/// its views; the page draws the call (media-native) without a connection of its own.
/// </summary>
public sealed class NativeCallMedia : ICallMedia
{
    private readonly RTPSession _rtp;
    private readonly Action<string> _log;
    private readonly Action<IPEndPoint, SDPMediaTypesEnum, RTCPCompoundPacket> _onReport;
    private readonly Dictionary<string, (uint Seq, long Lost)> _lost = [];

    public SDPAudioVideoMediaFormat? Audio { get; }
    public SDPAudioVideoMediaFormat? Video { get; }

    /// <summary>The call's audio, or null if the far end turned audio down.</summary>
    public CallAudio? CallAudio { get; }

    /// <summary>The call's media session, for its video (<see cref="NativeVideo"/>).</summary>
    public RTPSession Session => _rtp;

    /// <summary>Not done natively yet: the diagnostics' loss sliders only change the desktop's sending.</summary>
    public int AudioLossPercent { get; set; }
    public int VideoLossPercent { get; set; }

    /// <summary>Not raised yet: the desktop works it out from the far end's RTCP (MediaRelay).</summary>
    public event Action<bool>? TxLostChanged { add { } remove { } }

    public event Action<QualitySample>? Quality;

    public NativeCallMedia(RTPSession rtp, Action<string> log)
    {
        _rtp = rtp;
        _log = log;
        Audio = Negotiated(rtp.HasAudio ? rtp.AudioStream : null);
        Video = MediaRelay.HasNegotiatedVideo(rtp) ? Negotiated(rtp.VideoStream) : null;
        if (Audio is { } audio)
        {
            try { CallAudio = new CallAudio(rtp, audio.ToAudioFormat()); }
            catch (Exception ex) { log($"audio: couldn't start it: {ex.GetType().Name}: {ex.Message}"); }
        }
        _onReport = (_, kind, report) => OnReport(kind, report);
        rtp.OnReceiveReport += _onReport;
    }

    /// <summary>The codec agreed on the SIP side for a stream, or null if the far end turned the stream down.</summary>
    private static SDPAudioVideoMediaFormat? Negotiated(MediaStream? stream)
    {
        if (stream?.RemoteTrack == null || stream.RemoteTrack.StreamStatus == MediaStreamStatusEnum.Inactive) return null;
        try { return stream.GetSendingFormat(); }
        catch { return null; }
    }

    // Their reports about what we send: loss and jitter for Call quality, as the desktop's relay
    // passes them on (without the round trip yet).
    private void OnReport(SDPMediaTypesEnum kind, RTCPCompoundPacket report)
    {
        MediaStream? stream = kind == SDPMediaTypesEnum.audio ? (_rtp.HasAudio ? _rtp.AudioStream : null)
            : kind == SDPMediaTypesEnum.video ? (_rtp.HasVideo ? _rtp.VideoStream : null) : null;
        if (stream?.LocalTrack is not { } ours) return;
        var blocks = report.ReceiverReport?.ReceptionReports ?? report.SenderReport?.ReceptionReports;
        if (blocks == null) return;
        int clock = kind == SDPMediaTypesEnum.audio ? (Audio?.ClockRate() ?? 8000) : 90000;
        foreach (var rr in blocks)
        {
            if (rr.SSRC != ours.Ssrc) continue;
            string key = kind.ToString();
            // The running total from the fraction lost in each report (some stacks put the
            // interval's loss rather than the cumulative one in the report).
            double pct = rr.FractionLost / 256.0 * 100;
            _lost.TryGetValue(key, out var was);
            uint packets = was.Seq == 0 ? 0 : rr.ExtendedHighestSequenceNumber - was.Seq;
            long lost = was.Lost + (long)Math.Round(packets * pct / 100);
            _lost[key] = (rr.ExtendedHighestSequenceNumber, lost);
            Quality?.Invoke(new QualitySample("sent", key, pct, lost, rr.Jitter * 1000.0 / clock, null));
        }
    }

    public string Describe() =>
        $"audio {(Audio is { } a ? $"{a.Name()}/{a.ClockRate()}" : "none")}, video {(Video is { } v ? v.Name() : "none")} (native)";

    public Task<string?> PageOfferAsync() => Task.FromResult<string?>(null);

    public bool SetPageAnswer(string sdp) => false;

    /// <summary>RFC 4733 events from the session itself, which sends our audio too, so its numbering stays whole.</summary>
    public async Task<bool> SendDtmfAsync(byte digit, int payloadType, int clockRate, int toneMs = 160)
    {
        if (CallAudio is not { Live: true } || _rtp.IsClosed) return false;
        try
        {
            await _rtp.SendDtmf(digit, CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            _log($"DTMF not sent: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Video to someone new mid-stream wants a keyframe; not done natively yet.</summary>
    public void FarEndChanged() => _log("native media: the far end changed");

    public void Dispose()
    {
        _rtp.OnReceiveReport -= _onReport;
        CallAudio?.Dispose();
    }
}
