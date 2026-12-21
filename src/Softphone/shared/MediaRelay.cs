using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone;

/// <summary>
/// Joins a call's SIP media (an <see cref="RTPSession"/>) to the page's WebRTC media (a local
/// <see cref="RTCPeerConnection"/>), so the browser engine does all the media work: microphone and
/// camera capture, echo cancellation, encoding, decoding and rendering. C# never decodes anything.
///
/// The peer connection offers exactly the codecs the SIP side negotiated, with the same payload
/// types, so media passes straight through:
///  - audio packet by packet, with its RTP timestamp and sequence number kept, so the browser's
///    jitter buffer sees the far end's real timing and losses;
///  - video frame by frame (depacketised, then packetised again for the other side) with its RTP
///    timestamp kept.
/// Keyframe requests (PLI/FIR) are forwarded in both directions, and each side is asked for a
/// keyframe once the relay is up, so video starts without waiting for the next periodic one.
/// </summary>
public sealed class MediaRelay : ICallMedia
{
    /// <summary>The desktop's calls: their media through the page, a relay each.</summary>
    public static ICallMediaFactory Factory { get; } = new RelayFactory();

    private sealed class RelayFactory : ICallMediaFactory
    {
        public RTPSession CreateSession(bool offerVideo, bool webRtc, bool srtp, bool requireSrtp, RTCConfiguration? ice) => CreateSipSession(offerVideo, webRtc, srtp, requireSrtp, ice);
        public void AddVideoTrack(RTPSession rtp) => MediaRelay.AddVideoTrack(rtp);
        public ICallMedia Create(RTPSession rtp, Action<string> log) => new MediaRelay(rtp, log);
    }

    private readonly RTPSession _sip;
    private readonly Action<string> _log;
    private RTCPeerConnection? _pc;
    private volatile bool _up;

    /// <summary>
    /// The SIP side can carry media: always for plain RTP, and once ICE and DTLS are done for a
    /// WebRTC leg (a browser phone). Until then what the page sends is dropped.
    /// </summary>
    private bool SipReady => !_sip.IsClosed && (_sip is not RTCPeerConnection p || p.connectionState == RTCPeerConnectionState.connected);
    private Action<RTCPeerConnectionState>? _sipPcState;

    public SDPAudioVideoMediaFormat? Audio { get; }
    public SDPAudioVideoMediaFormat? Video { get; }

    /// <summary>
    /// Every audio codec both SIP ends can do, the one we send first. Each end of a SIP call may
    /// send a different one of the codecs both offered (here Opus one way and G722 the other is
    /// common), so the page must be ready to receive any of them, not just the one we send.
    /// </summary>
    private readonly List<SDPAudioVideoMediaFormat> _audioFormats = [];

    private long _audioIn, _audioOut, _videoIn, _videoOut, _pliIn, _pliOut, _rtcpFromSip, _rtcpFromPage, _pliPageUnderAudio;
    private volatile uint _sipVideoSsrc, _pageVideoSsrc;
    // SIP audio to the page goes out as one stream, whoever sends it. When the far end changes (a
    // transfer, or a call taken over in place) the new one's sequence numbers and timestamps start
    // anywhere, and a page that sees them jump on the same stream drops them as late or duplicate
    // ("no audio arriving") until they happen to catch up. So they're carried on from ours: an
    // offset per source, set when its first packet arrives. The old source's stragglers are dropped.
    private uint _sipAudioSsrc, _oldSipAudioSsrc, _audioTs, _audioTsStep, _audioTsOffset;
    private ushort _audioSeq, _audioSeqOffset;
    private bool _audioSent;
    private Action<System.Net.IPEndPoint, SDPMediaTypesEnum, RTPPacket>? _sipRtp;
    private Action<System.Net.IPEndPoint, uint, byte[], VideoFormat>? _sipFrame;
    private Action<System.Net.IPEndPoint, SDPMediaTypesEnum, RTCPCompoundPacket>? _sipReport;

    // One-way audio out: their RTCP receiver reports say how far into our audio they've got.
    private uint? _rrHighestSeq;
    private long _rrAudioOut;
    private bool _txLost;

    /// <summary>
    /// They've put us on hold the SIP way, so our side of the audio is recvonly (or inactive) and
    /// the RTP session won't send. The page sends silence on a call held like that, and it goes
    /// anyway, straight onto the RTP socket: our NAT binding stays open, and when they resume
    /// there's a stream already flowing to latch onto. Not on an encrypted leg (a browser phone),
    /// which would need SRTP; there it's dropped as before. False if the session sends it itself.
    /// </summary>
    private bool SendPastTheirHold(RTPPacket pkt)
    {
        var stream = _sip.AudioStream;
        var track = stream?.LocalTrack;
        if (stream == null || track == null || track.StreamStatus is not (MediaStreamStatusEnum.RecvOnly or MediaStreamStatusEnum.Inactive)) return false;
        if (_sip is RTCPeerConnection || stream.GetSecurityContext() != null || stream.DestinationEndPoint == null || !stream.HasRtpChannel()) return true;
        var copy = new RTPPacket(pkt.Payload.Length);
        copy.Header.SyncSource = track.Ssrc;
        copy.Header.SequenceNumber = pkt.Header.SequenceNumber;
        copy.Header.Timestamp = pkt.Header.Timestamp;
        copy.Header.MarkerBit = pkt.Header.MarkerBit;
        copy.Header.PayloadType = pkt.Header.PayloadType;
        Buffer.BlockCopy(pkt.Payload, 0, copy.Payload, 0, pkt.Payload.Length);
        stream.GetRTPChannel().Send(RTPChannelSocketsEnum.RTP, stream.DestinationEndPoint, copy.GetBytes());
        return true;
    }

    /// <summary>
    /// True when the far end's RTCP shows our audio isn't reaching them (one-way audio), false
    /// when it is again. Far ends that send no RTCP never raise it.
    /// </summary>
    public event Action<bool>? TxLostChanged;
    private System.Threading.Timer? _statsTimer;

    /// <summary>An RTCP reception report on the SIP leg (see <see cref="QualitySample"/>).</summary>
    public event Action<QualitySample>? Quality;
    private Action<SDPMediaTypesEnum, RTCPCompoundPacket>? _sipSendReport;

    /// <summary>
    /// Simulated loss (the diagnostics sliders, or --loss-audio/--loss-video): the percentage of
    /// the audio and video packets we send on the SIP leg that are dropped instead, at random.
    /// Each dropped packet still uses up its sequence number, so the far end sees a real gap and
    /// counts it in its RTCP reports.
    /// </summary>
    public int AudioLossPercent { get => _audioLoss; set => _audioLoss = value; }
    public int VideoLossPercent { get => _videoLoss; set => _videoLoss = value; }
    private volatile int _audioLoss, _videoLoss;
    private readonly Dictionary<string, (uint Seq, double Lost)> _lossTotals = [];

    // DTMF (RFC 4733): the last audio packet sent to the SIP side, and how far the page's audio
    // sequence numbers have been moved along: to make room for the event packets put in between,
    // and, with its timestamps, to carry on from an earlier relay's (see SipAudioOut).
    private readonly object _audioOutLock;
    private ushort _seqShift, _lastAudioSeq;
    private uint _tsShift, _lastAudioTs;
    private bool _audioSeen;
    private readonly SemaphoreSlim _dtmfOne = new(1, 1);

    /// <summary>
    /// Our audio on a call's SIP leg: the last sequence number and timestamp sent on it, and the
    /// usual step between packets. One per SIP session, kept across relays: adding video builds
    /// the relay again, with a new page connection whose audio starts at new random sequence
    /// numbers and timestamps. Passed on as they were, our SIP stream (the same SSRC) would jump,
    /// and a jump back has an SRTP far end's replay check drop every packet ("SRTP unprotect
    /// failed for audio, result -4") until the new numbers catch up with the old, up to minutes
    /// later. So the next relay carries on from where the last one stopped. It's also the relays'
    /// lock on our audio out, so an old relay's last packet and the new one's first can't cross.
    /// A plugin's audio on the call (<see cref="PluginMedia"/>) goes on the same numbering, so
    /// taking the call over from a plugin carries on from its last packet too.
    /// </summary>
    internal sealed class SipAudioOut { public ushort Seq; public uint Ts, TsStep; public bool Sent; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RTPSession, SipAudioOut> SipAudioOuts = new();
    private readonly SipAudioOut _sipAudioOut;

    /// <summary>The call's audio out on its SIP leg (see <see cref="SipAudioOut"/>); lock it while using it.</summary>
    internal static SipAudioOut SipAudioOutOf(RTPSession sip) => SipAudioOuts.GetOrCreateValue(sip);

    /// <summary>
    /// Our video on a call's SIP leg: the timestamp last sent on it, and when (a
    /// <see cref="System.Diagnostics.Stopwatch"/> timestamp). One per SIP session, as
    /// <see cref="SipAudioOut"/> is for audio. A plugin's video on the call (<see cref="PluginMedia"/>)
    /// and the page's, once you take the call over, go out on the one stream: its sequence numbers
    /// are the track's, and carry on by themselves, but each sender's timestamps start anywhere.
    /// So the page's carry on from the plugin's last, moved on by the time between them, rather
    /// than jump. Lock it while using it.
    /// </summary>
    internal sealed class SipVideoOut
    {
        public uint Ts;
        public long At;
        public bool Sent;

        /// <summary>
        /// The shift onto the call's timeline for a sender whose first frame is stamped
        /// <paramref name="firstTs"/>: carrying on from the last sent, or none (0) if nothing has been.
        /// </summary>
        public uint ShiftFor(uint firstTs)
        {
            if (!Sent) return 0;
            long elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - At) * 90000 / System.Diagnostics.Stopwatch.Frequency;
            return Ts + (uint)Math.Clamp(elapsed, 1, int.MaxValue) - firstTs;
        }

        public void Sending(uint ts) => (Ts, At, Sent) = (ts, System.Diagnostics.Stopwatch.GetTimestamp(), true);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RTPSession, SipVideoOut> SipVideoOuts = new();
    private readonly SipVideoOut _sipVideoOut;
    private uint _videoTsShift;
    private bool _videoShiftSet;

    /// <summary>The call's video out on its SIP leg (see <see cref="SipVideoOut"/>); lock it while using it.</summary>
    internal static SipVideoOut SipVideoOutOf(RTPSession sip) => SipVideoOuts.GetOrCreateValue(sip);

    /// <summary>
    /// Sends a DTMF digit (0–15: 0–9, * is 10, # is 11) as an RFC 4733 telephone-event on the
    /// SIP leg, in the page's audio stream: the event's timestamp is the audio's at the moment the
    /// key was pressed, and its packets take the next sequence numbers, the audio after it moving
    /// along to match. (RTPSession.SendDtmf keeps a timestamp and sequence of its own, which here,
    /// with the page's audio relayed as it is, would jump about.) The audio goes on meanwhile.
    /// One digit at a time: presses queue. False if no audio has gone yet to put it in.
    /// </summary>
    public async Task<bool> SendDtmfAsync(byte digit, int payloadType, int clockRate, int toneMs = 160)
    {
        await _dtmfOne.WaitAsync();
        try
        {
            uint ts;
            lock (_audioOutLock)
            {
                if (!_audioSeen || !SipReady) return false;
                ts = _lastAudioTs;
            }
            const int packetMs = 20;
            ushort step = (ushort)(clockRate * packetMs / 1000), total = (ushort)(clockRate * toneMs / 1000);
            void Send(bool end, ushort duration, int marker)
            {
                ushort seq;
                lock (_audioOutLock) { _seqShift++; seq = ++_lastAudioSeq; _sipAudioOut.Seq = seq; }
                var payload = new RTPEvent(digit, end, RTPEvent.DEFAULT_VOLUME, duration, payloadType).GetEventPayload();
                _sip.SendRtpRaw(SDPMediaTypesEnum.audio, payload, ts, marker, payloadType, seq);
            }
            // The start (marker bit on the first), an update every 20 ms, then the end, three times
            // over as RFC 4733 suggests for the packets that matter most.
            Send(false, step, 1);
            for (ushort d = step; d < total; )
            {
                await Task.Delay(packetMs);
                d = (ushort)Math.Min(total, d + step);
                if (d < total) Send(false, d, 0);
            }
            for (int i = 0; i < 3; i++) Send(true, total, 0);
            // A short gap before the next digit, so two of the same aren't heard as one.
            await Task.Delay(60);
            return true;
        }
        finally { _dtmfOne.Release(); }
    }


    /// <summary>
    /// The audio and video codecs we offer on the SIP side, in order of preference. All are ones
    /// the browser can do. Video is offered for a video call, and when answering (so a video
    /// offer can be accepted, or video added later), unless the account has video turned off.
    ///
    /// Calls over SIP WebSocket are with browser phones, which only do WebRTC media (ICE,
    /// DTLS-SRTP, rtcp-mux, bundle), so for those the SIP side is a peer connection of its own;
    /// it's an RTPSession too, so the relay works the same either way. Everything else is RTP,
    /// with SRTP offered best effort (<paramref name="srtp"/>): SDES keys on RTP/AVP media lines,
    /// which a phone without SRTP ignores and answers plain RTP, and one with SRTP takes up. An
    /// offer of RTP/SAVP (SRTP required) is answered with SRTP, and one without keys plain RTP.
    /// With <paramref name="requireSrtp"/> our offer is RTP/SAVP, for a phone that requires SRTP
    /// and so turns down keys on RTP/AVP. A WebRTC session asks <paramref name="ice"/>'s STUN and
    /// TURN servers for candidates (Settings › Network).
    /// </summary>
    public static RTPSession CreateSipSession(bool offerVideo = true, bool webRtc = false, bool srtp = true, bool requireSrtp = false, RTCConfiguration? ice = null)
    {
        RTPSession rtp = webRtc ? new TextPeerConnection(ice) : new RTPSession(new RtpSessionConfig
        {
            RtpSecureMediaOption = requireSrtp ? RtpSecureMediaOptionEnum.SdpCryptoNegotiation
                : srtp ? RtpSecureMediaOptionEnum.SdpCryptoBestEffort : RtpSecureMediaOptionEnum.None,
        });
        rtp.addTrack(new MediaStreamTrack(new List<AudioFormat>
        {
            new(111, "OPUS", 48000, 2, "minptime=10;useinbandfec=1"),
            new(SDPWellKnownMediaFormatsEnum.G722),
            new(SDPWellKnownMediaFormatsEnum.PCMU),
            new(SDPWellKnownMediaFormatsEnum.PCMA),
        }));
        if (offerVideo) AddVideoTrack(rtp);
        return rtp;
    }

    /// <summary>
    /// Adds our video codecs to a session: at the start of a video call, or to add video to an
    /// audio one. <paramref name="codecs"/>, if given, are the only ones it may have, in their
    /// order of preference (a plugin's: those it can encode, see <see cref="SIPSorcery.Softphone.Plugins.PluginProtocol.VideoCodecs"/>);
    /// none of ours among them, it gets no video.
    /// </summary>
    public static void AddVideoTrack(RTPSession rtp, IReadOnlyList<string>? codecs = null)
    {
        if (rtp.HasVideo) return;
        var ours = new List<VideoFormat>
        {
            // H264 first: more SIP phones and PBXs take it (and many have hardware for it).
            new(VideoCodecsEnum.H264, 102, 90000, "packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1"),
            new(VideoCodecsEnum.VP8, 96),
        };
        if (codecs != null)
        {
            // A plugin's call may have VP9 too: the relay passes any codec the browser does on, but
            // our own calls keep to these two. Not payload type 98, VP9's usual: real-time text has it.
            ours.Add(new(VideoCodecsEnum.VP9, 104, 90000, "profile-id=0"));
            ours = codecs.SelectMany(name => ours.Where(f => f.FormatName.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
            if (ours.Count == 0) return;
        }
        rtp.addTrack(new MediaStreamTrack(ours));
        rtp.MaxReconstructedVideoFrameSize = 4 * 1024 * 1024;
    }

    /// <summary>
    /// True once both SIP ends have agreed on video: we have video codecs of our own, and their
    /// SDP has a video line that isn't turned down (port 0). A session can have a video stream
    /// without either: SIPSorcery makes one, with an inactive local track, for any m=video it's
    /// offered. Nor is video agreed on a stream with no RTP channel (on a SIP call, not WebRTC's
    /// bundled one): that's one we answered with port 0. Its track isn't always inactive: a
    /// re-INVITE sets it to their direction (they put the call on hold with video added, which
    /// we declined, then took it off hold), and video sent on it went nowhere.
    /// </summary>
    public static bool HasNegotiatedVideo(RTPSession rtp) =>
        rtp.HasVideo && rtp.VideoLocalTrack is { StreamStatus: not MediaStreamStatusEnum.Inactive } &&
        (rtp is RTCPeerConnection || rtp.VideoStream.HasRtpChannel()) &&
        rtp.RemoteDescription?.Media.Any(m => m.Media == SDPMediaTypesEnum.video && m.Port != 0) == true &&
        Negotiated(rtp.VideoStream).HasValue &&
        // A connection test's video line carries the probe (PathProbe), not pictures.
        !PathProbe.ProbeOnly(rtp.VideoStream);

    public MediaRelay(RTPSession sip, Action<string> log)
    {
        _sip = sip;
        _log = log;
        _audioOutLock = _sipAudioOut = SipAudioOuts.GetOrCreateValue(sip);
        _sipVideoOut = SipVideoOuts.GetOrCreateValue(sip);
        Audio = Negotiated(sip.HasAudio ? sip.AudioStream : null);
        Video = HasNegotiatedVideo(sip) ? Negotiated(sip.VideoStream) : null;
        if (Audio.HasValue)
        {
            _audioFormats.Add(Audio.Value);
            var both = SDPAudioVideoMediaFormat.GetCompatibleFormats(sip.AudioStream.LocalTrack.Capabilities, sip.AudioStream.RemoteTrack.Capabilities);
            _audioFormats.AddRange(both.Where(f => f.ID != Audio.Value.ID && !f.Name().Equals("telephone-event", StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>The codec agreed on the SIP side for a stream, or null if the far end turned the stream down.</summary>
    internal static SDPAudioVideoMediaFormat? Negotiated(MediaStream? stream)
    {
        if (stream?.RemoteTrack == null || stream.RemoteTrack.StreamStatus == MediaStreamStatusEnum.Inactive) return null;
        try { return stream.GetSendingFormat(); }
        catch { return null; }
    }

    public string Describe() =>
        $"audio {(Audio.HasValue ? string.Join(" ", _audioFormats.Select(f => $"{f.Name()}/{f.ClockRate()}")) : "none")}, " +
        $"video {(Video.HasValue ? Video.Value.Name() : "none")}";

    /// <summary>Creates the peer connection and its offer for the page.</summary>
    public async Task<string> CreateOfferAsync()
    {
        var pc = new RTCPeerConnection(new RTCConfiguration { X_UseRtpFeedbackProfile = true });
        if (Audio.HasValue) pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false, _audioFormats));
        if (Video.HasValue) pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, [Video.Value]));
        _pc = pc;

        pc.onconnectionstatechange += state =>
        {
            _log($"page media {state}");
            if (state == RTCPeerConnectionState.connected)
            {
                _up = true;
                RequestKeyframe(_sip, _sipVideoSsrc);
                _statsTimer ??= new System.Threading.Timer(_ => _log($"relay: audio sip->page {_audioIn} page->sip {_audioOut}, video frames sip->page {_videoIn} page->sip {_videoOut}, keyframe requests from sip {_pliIn} from page {_pliOut} (under audio {_pliPageUnderAudio}), rtcp reports from sip {_rtcpFromSip} from page {_rtcpFromPage}, sip video ssrc ours {_sip.VideoLocalTrack?.Ssrc} theirs {_sipVideoSsrc}"), null, 5000, 5000);
            }
            else if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
            {
                _up = false;
            }
        };

        // SIP -> page. Kept in fields so Dispose can unhook them: adding video to a call builds a
        // new relay on the same SIP session.
        _sipRtp = (_, kind, pkt) =>
        {
            if (kind == SDPMediaTypesEnum.video && _sipVideoSsrc != pkt.Header.SyncSource)
            {
                // Video from a new source (the far end changed: a transfer, or a call taken over
                // in place) starts mid-stream, and the page can't decode it until a keyframe: ask
                // for one now rather than wait for their next periodic one.
                bool changed = _sipVideoSsrc != 0;
                _sipVideoSsrc = pkt.Header.SyncSource;
                if (changed && _up)
                {
                    _log($"relay: their video is from a new source ({pkt.Header.SyncSource}): asking it for a keyframe");
                    RequestKeyframe(_sip, _sipVideoSsrc);
                }
            }
            if (_up && kind == SDPMediaTypesEnum.audio) SipAudioToPage(pc, pkt);
        };
        _sipFrame = (_, ts, frame, _) =>
        {
            if (_up) { _videoIn++; pc.SendVideoAt(ts, frame); }
        };
        _sipReport = (_, kind, report) =>
        {
            // A WebRTC leg bundles audio and video on one transport, so a report can arrive under
            // either kind: what it's about is found by our SSRCs, not by the kind it came with.
            bool bundled = _sip is RTCPeerConnection;
            _rtcpFromSip++;
            if ((kind == SDPMediaTypesEnum.video || bundled) && WantsKeyframe(report, _sip.VideoLocalTrack?.Ssrc)) { _pliIn++; RequestKeyframe(pc, _pageVideoSsrc); }
            var samples = Samples(report).ToList();
            var audio = samples.FirstOrDefault(r => r.SSRC == _sip.AudioLocalTrack?.Ssrc);
            var video = samples.FirstOrDefault(r => r.SSRC == _sip.VideoLocalTrack?.Ssrc);
            if (audio != null || (kind == SDPMediaTypesEnum.audio && !bundled)) CheckAudioReachingThem(audio);
            if (audio != null) RaiseQuality("sent", SDPMediaTypesEnum.audio, audio);
            if (video != null) RaiseQuality("sent", SDPMediaTypesEnum.video, video);
        };
        _sipSendReport = (kind, report) =>
        {
            if (kind == SDPMediaTypesEnum.video) RaiseQuality("received", kind, Samples(report).FirstOrDefault());
        };
        _sip.OnRtpPacketReceived += _sipRtp;
        _sip.OnVideoFrameReceived += _sipFrame;
        _sip.OnReceiveReport += _sipReport;
        _sip.OnSendReport += _sipSendReport;

        // A WebRTC SIP leg connects in its own time: once it does, each side is asked for a
        // keyframe, so the video starts without waiting for the next periodic one.
        if (_sip is RTCPeerConnection sipPc)
        {
            _sipPcState = state =>
            {
                if (state != RTCPeerConnectionState.connected || !_up) return;
                RequestKeyframe(_sip, _sipVideoSsrc);
                RequestKeyframe(pc, _pageVideoSsrc);
            };
            sipPc.onconnectionstatechange += _sipPcState;
        }

        // Page -> SIP. Audio goes on with the page's sequence numbers, moved along by one for each
        // DTMF packet put in between (see SendDtmfAsync), so the far end sees no gap or repeat,
        // and on a SIP leg an earlier relay sent on, moved with the timestamps to carry on from
        // that relay's last packet (see SipAudioOut).
        pc.OnRtpPacketReceived += (_, kind, pkt) =>
        {
            if (kind == SDPMediaTypesEnum.video) _pageVideoSsrc = pkt.Header.SyncSource;
            if (kind != SDPMediaTypesEnum.audio) return;
            var h = pkt.Header;
            bool carriedOn = false;
            lock (_audioOutLock)
            {
                if (!_audioSeen && _sipAudioOut.Sent)
                {
                    // One packet on from the last sent, as the start of a talkspurt.
                    _seqShift = (ushort)(_sipAudioOut.Seq + 1 - h.SequenceNumber);
                    _tsShift = _sipAudioOut.Ts + (_sipAudioOut.TsStep == 0 ? 960u : _sipAudioOut.TsStep) - h.Timestamp;
                    h.MarkerBit = 1;
                    carriedOn = true;
                }
                ushort seq = (ushort)(h.SequenceNumber + _seqShift);
                uint ts = h.Timestamp + _tsShift;
                // The usual step between packets (a frame's worth of samples), for the next relay.
                uint step = ts - _lastAudioTs;
                if (_audioSeen && (ushort)(seq - _lastAudioSeq) == 1 && step > 0 && step <= 48000) _sipAudioOut.TsStep = step;
                (h.SequenceNumber, h.Timestamp) = (seq, ts);
                (_lastAudioSeq, _lastAudioTs, _audioSeen) = (seq, ts, true);
                (_sipAudioOut.Seq, _sipAudioOut.Ts, _sipAudioOut.Sent) = (seq, ts, true);
            }
            if (carriedOn) _log("relay: our audio carries on its sequence and timestamps on the SIP side from the relay before");
            if (Lose(AudioLossPercent)) return;
            if (SipReady && ++_audioOut > 0 && !SendPastTheirHold(pkt))
                _sip.SendRtpRaw(SDPMediaTypesEnum.audio, pkt.Payload, pkt.Header.Timestamp, pkt.Header.MarkerBit, pkt.Header.PayloadType, pkt.Header.SequenceNumber);
        };
        pc.OnVideoFrameReceived += (_, ts, frame, _) =>
        {
            if (!SipReady) return;
            _videoOut++;
            ts = SipVideoTimestamp(ts);
            if (VideoLossPercent > 0) SendVideoLossy(ts, frame);
            else _sip.SendVideoAt(ts, frame);
        };
        pc.OnReceiveReport += (_, kind, report) =>
        {
            // The page's leg is bundled too: a keyframe request can come under either kind, so
            // it's found by our video SSRC. (Counted apart when it came under audio.)
            _rtcpFromPage++;
            if (WantsKeyframe(report, pc.VideoLocalTrack?.Ssrc))
            {
                _pliOut++;
                if (kind != SDPMediaTypesEnum.video) _pliPageUnderAudio++;
                RequestKeyframe(_sip, _sipVideoSsrc);
            }
        };

        var offer = pc.createOffer();
        await pc.setLocalDescription(offer);
        // SIPSorcery's video formats offer "nack pli" and "ccm fir", so the browser asks for
        // keyframes when it needs one.
        return offer.sdp;
    }

    /// <summary>
    /// The page's video timestamp on the SIP leg: carried on from the video sent on it before this
    /// relay (a plugin's, on a call taken over from one; see <see cref="SipVideoOut"/>), else as it is.
    /// </summary>
    private uint SipVideoTimestamp(uint pageTs)
    {
        bool carriedOn = false;
        uint ts;
        lock (_sipVideoOut)
        {
            if (!_videoShiftSet)
            {
                _videoTsShift = _sipVideoOut.ShiftFor(pageTs);
                carriedOn = _sipVideoOut.Sent;
                _videoShiftSet = true;
            }
            ts = pageTs + _videoTsShift;
            _sipVideoOut.Sending(ts);
        }
        if (carriedOn) _log("relay: our video carries on its timestamps on the SIP side from the video before");
        return ts;
    }

    /// <summary>
    /// Each RTCP report from the far end lists, for every source it hears, the highest sequence
    /// number it has received. If we've sent a good number of packets since the last report and
    /// that number hasn't moved, or our source isn't listed at all, our audio isn't arriving.
    /// </summary>
    private void CheckAudioReachingThem(ReceptionReportSample? ours)
    {
        if (_sip.AudioLocalTrack == null || !_up) return;
        bool lost;
        if (ours == null)
        {
            // Not listed: they've heard nothing from us, once we've had time to send (2 s of audio).
            lost = _audioOut > 100;
        }
        else
        {
            lost = _rrHighestSeq == ours.ExtendedHighestSequenceNumber && _audioOut - _rrAudioOut > 50;
            _rrHighestSeq = ours.ExtendedHighestSequenceNumber;
        }
        _rrAudioOut = _audioOut;
        if (lost == _txLost) return;
        _txLost = lost;
        _log(lost ? "their RTCP says our audio isn't reaching them" : "their RTCP says our audio is reaching them again");
        TxLostChanged?.Invoke(lost);
    }

    private static IEnumerable<ReceptionReportSample> Samples(RTCPCompoundPacket report) =>
        (report.ReceiverReport?.ReceptionReports ?? []).Concat(report.SenderReport?.ReceptionReports ?? []);

    /// <summary>Turns a reception report into a <see cref="QualitySample"/>: percent, milliseconds and a running loss total.</summary>
    private void RaiseQuality(string dir, SDPMediaTypesEnum kind, ReceptionReportSample? rr)
    {
        if (rr == null || !_up || Quality == null) return;
        bool audio = kind == SDPMediaTypesEnum.audio;
        if (!audio && kind != SDPMediaTypesEnum.video) return;

        // Jitter is in RTP timestamp units: the clock of the codec (audio is only ever "sent").
        int clock = 90000;
        if (audio) clock = Audio is { } f && f.RtpClockRate() > 0 ? f.RtpClockRate() : 8000;
        double fraction = rr.FractionLost / 256.0;

        // Running total: the fraction lost times the packets expected since the last report
        // (the change in the highest sequence number).
        string key = dir + kind;
        uint seq = rr.ExtendedHighestSequenceNumber;
        double total = 0;
        lock (_lossTotals)
        {
            if (_lossTotals.TryGetValue(key, out var last))
            {
                uint expected = seq - last.Seq;
                total = last.Lost + (expected < 100_000 ? fraction * expected : 0);
            }
            _lossTotals[key] = (seq, total);
        }

        // Round trip (RFC 3550 6.4.1): the library works it out from this report before raising it,
        // on the clock its sender reports are stamped from.
        double? rtt = null;
        if (dir == "sent" && rr.LastSenderReportTimestamp != 0 &&
            (audio ? (MediaStream)_sip.AudioStream : _sip.VideoStream)?.RtcpSession is { } rtcp && rtcp.RoundTripTime > TimeSpan.Zero)
        {
            double ms = rtcp.RoundTripTime.TotalMilliseconds;
            if (ms < 10_000) rtt = Math.Round(ms, 1);
        }

        Quality(new QualitySample(dir, audio ? "audio" : "video", Math.Round(fraction * 100, 1), (long)Math.Round(total),
            Math.Round(rr.Jitter * 1000.0 / clock, 1), rtt));
    }

    /// <summary>SIPSorcery's own packet size for video (its RTP_MAX_PAYLOAD, which is internal).</summary>
    private const int MaxVideoPayload = 1200;

    /// <summary>The picture ID on the VP9 packets <see cref="SendVideoLossy"/> makes.</summary>
    private int _vp9PictureId = Random.Shared.Next(Vp9Packetiser.MAX_PICTURE_ID + 1);

    private static bool Lose(int percent) => percent > 0 && Random.Shared.Next(100) < percent;

    /// <summary>
    /// Sends a video frame as SIPSorcery would (the same packetisation for VP8, VP9 and H264), but
    /// drops packets at random. SIPSorcery packetises inside the library with no way to drop a
    /// packet, so with loss on the relay packetises here and sends each packet with the next
    /// sequence number from the track: lost ones leave a gap, and turning loss off goes back to
    /// SIPSorcery's own sending with the numbering carrying on.
    /// </summary>
    private void SendVideoLossy(uint ts, byte[] frame)
    {
        var track = _sip.VideoLocalTrack;
        if (track == null || Video is not { } format) return;
        int pt = format.ID, max = MaxVideoPayload;
        void Send(byte[] payload, int marker)
        {
            ushort seq = track.GetNextSeqNum();
            if (!Lose(VideoLossPercent)) _sip.SendRtpRaw(SDPMediaTypesEnum.video, payload, ts, marker, pt, seq);
        }

        if (format.Name().Equals("VP8", StringComparison.OrdinalIgnoreCase))
        {
            // RFC 7741: a one-byte descriptor, with the start-of-partition bit on the first packet.
            for (int offset = 0; offset < frame.Length; offset += max)
            {
                int len = Math.Min(max, frame.Length - offset);
                var payload = new byte[len + 1];
                payload[0] = offset == 0 ? (byte)0x10 : (byte)0x00;
                Buffer.BlockCopy(frame, offset, payload, 1, len);
                Send(payload, offset + len >= frame.Length ? 1 : 0);
            }
        }
        else if (format.Name().Equals("VP9", StringComparison.OrdinalIgnoreCase))
        {
            // RFC 9628: SIPSorcery's own payloads, each with its descriptor, a picture ID a frame.
            var payloads = Vp9Packetiser.Packetize(frame, max, Vp9Packetiser.IsKeyFrame(frame), _vp9PictureId);
            _vp9PictureId = (_vp9PictureId + 1) & Vp9Packetiser.MAX_PICTURE_ID;
            for (int i = 0; i < payloads.Count; i++) Send(payloads[i], i == payloads.Count - 1 ? 1 : 0);
        }
        else
        {
            // H264 (RFC 6184): each NAL whole if it fits, else in FU-A fragments.
            foreach (var nal in H264Packetiser.ParseNals(frame))
            {
                var data = nal.NAL;
                if (data.Length <= max) { Send(data, nal.IsLast ? 1 : 0); continue; }
                for (int offset = 1; offset < data.Length; offset += max)
                {
                    int len = Math.Min(max, data.Length - offset);
                    bool first = offset == 1, last = offset + len >= data.Length;
                    var header = H264Packetiser.GetH264RtpHeader(data[0], first, last);
                    var payload = new byte[header.Length + len];
                    Buffer.BlockCopy(header, 0, payload, 0, header.Length);
                    Buffer.BlockCopy(data, offset, payload, header.Length, len);
                    Send(payload, nal.IsLast && last ? 1 : 0);
                }
            }
        }
    }

    async Task<string?> ICallMedia.PageOfferAsync() => await CreateOfferAsync();

    bool ICallMedia.SetPageAnswer(string sdp) => _pc != null && SetAnswer(sdp);

    public bool SetAnswer(string sdp)
    {
        var result = _pc!.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = sdp });
        if (result != SetDescriptionResultEnum.OK) _log($"page answer rejected: {result}");
        return result == SetDescriptionResultEnum.OK;
    }

    /// <summary>A PLI or FIR in the report; with mediaSsrc, only one about that stream (a bundled leg's feedback can arrive under audio).</summary>
    internal static bool WantsKeyframe(RTCPCompoundPacket report, uint? mediaSsrc = null) =>
        report.FeedbackMessages.Any(f => f.Header.PacketType == RTCPReportTypesEnum.PSFB &&
            f.Header.PayloadFeedbackMessageType is PSFBFeedbackTypesEnum.PLI or PSFBFeedbackTypesEnum.FIR &&
            (mediaSsrc == null || f.MediaSSRC == mediaSsrc || f.MediaSSRC == 0));

    /// <summary>
    /// Asks the sender of the video this session receives for a keyframe. The far end routes
    /// feedback by its media SSRC, so it's the SSRC their video actually arrives with, learned
    /// from RTP, falling back to the one in their SDP.
    /// </summary>
    internal static void RequestKeyframe(RTPSession session, uint learnedSsrc)
    {
        if (session.IsClosed || !session.HasVideo || session.VideoRemoteTrack == null) return;
        var mediaSsrc = learnedSsrc != 0 ? learnedSsrc : session.VideoRemoteTrack.Ssrc;
        if (mediaSsrc == 0) return;
        var pli = new RTCPFeedback(session.VideoLocalTrack.Ssrc, mediaSsrc, PSFBFeedbackTypesEnum.PLI);
        session.SendRtcpFeedback(SDPMediaTypesEnum.video, pli);
    }

    /// <summary>
    /// SIP audio to the page, its sequence numbers and timestamps carried on across a change of
    /// far end (see _sipAudioSsrc). Called on the SIP receive thread only.
    /// </summary>
    private void SipAudioToPage(RTCPeerConnection pc, RTPPacket pkt)
    {
        var h = pkt.Header;
        bool marker = h.MarkerBit == 1;
        if (h.SyncSource != _sipAudioSsrc)
        {
            if (h.SyncSource == _oldSipAudioSsrc) return;   // the one before, still sending: not the call any more
            if (_audioSent)
            {
                // Pick up one packet on from the last we sent, as the start of a talkspurt.
                _audioSeqOffset = (ushort)(_audioSeq + 1 - h.SequenceNumber);
                _audioTsOffset = _audioTs + (_audioTsStep == 0 ? 960u : _audioTsStep) - h.Timestamp;
                marker = true;
                _log($"relay: their audio is from a new source ({h.SyncSource}): carrying on our sequence and timestamps to the page");
            }
            _oldSipAudioSsrc = _sipAudioSsrc;
            _sipAudioSsrc = h.SyncSource;
        }
        ushort seq = (ushort)(h.SequenceNumber + _audioSeqOffset);
        uint ts = h.Timestamp + _audioTsOffset;
        // The usual step between packets (a frame's worth of samples), for the next change.
        uint step = ts - _audioTs;
        if (_audioSent && (ushort)(seq - _audioSeq) == 1 && step > 0 && step <= 48000) _audioTsStep = step;
        (_audioSeq, _audioTs, _audioSent) = (seq, ts, true);
        _audioIn++;
        pc.SendRtpRaw(SDPMediaTypesEnum.audio, pkt.Payload, ts, marker ? 1 : 0, h.PayloadType, seq);
    }

    /// <summary>
    /// The call's far end has changed (a transfer, or a call taken over in place): our video
    /// reaches someone new mid-stream, so the page sends a keyframe now, and theirs is asked
    /// for one too (and again when their video's first packet arrives, see the SIP RTP handler).
    /// Ours is asked for again a second and two and a half seconds on. The first can reach them
    /// before they can decrypt it (with SDES they get our keys in our answer, which can follow
    /// our media), and their own request for one then often comes within the ~300 ms in which
    /// the browser's encoder ignores another. Without a keyframe a decoder that shows what it
    /// can paints our picture over the last one it had (the transferor's "On hold" card).
    /// </summary>
    public void FarEndChanged()
    {
        if (!_up || _pc is not { } pc) return;
        RequestKeyframe(pc, _pageVideoSsrc);
        RequestKeyframe(_sip, _sipVideoSsrc);
        _ = KeyframesAgain(pc);
    }

    private async Task KeyframesAgain(RTCPeerConnection pc)
    {
        foreach (var wait in new[] { 1000, 1500 })
        {
            await Task.Delay(wait);
            if (!_up || _pc != pc) return;
            RequestKeyframe(pc, _pageVideoSsrc);
        }
    }

    public void Dispose()
    {
        _up = false;
        if (_sipRtp != null) _sip.OnRtpPacketReceived -= _sipRtp;
        if (_sipFrame != null) _sip.OnVideoFrameReceived -= _sipFrame;
        if (_sipReport != null) _sip.OnReceiveReport -= _sipReport;
        if (_sipSendReport != null) _sip.OnSendReport -= _sipSendReport;
        if (_sipPcState != null && _sip is RTCPeerConnection sipPc) sipPc.onconnectionstatechange -= _sipPcState;
        _statsTimer?.Dispose();
        try { _pc?.close(); } catch { }
    }
}
