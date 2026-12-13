using SIPSorcery.Net;

namespace SIPSorcery.Softphone;

/// <summary>
/// A connected call's media, as <see cref="Phone"/> sees it, whoever does the work: on the desktop
/// the page's WebRTC, through a <see cref="MediaRelay"/>; on the iPhone, native audio and video,
/// the iOS app's own. One per call, made again when video is added to it.
/// </summary>
public interface ICallMedia : IDisposable
{
    /// <summary>The audio codec agreed on the SIP side, or null if the far end turned audio down.</summary>
    SDPAudioVideoMediaFormat? Audio { get; }

    /// <summary>The video codec agreed on the SIP side, or null if the call has no video.</summary>
    SDPAudioVideoMediaFormat? Video { get; }

    /// <summary>
    /// Simulated loss (the diagnostics sliders, or --loss-audio/--loss-video): the percentage of
    /// the audio and video packets we send that are dropped instead, at random.
    /// </summary>
    int AudioLossPercent { get; set; }
    int VideoLossPercent { get; set; }

    /// <summary>
    /// True when the far end's RTCP shows our audio isn't reaching them (one-way audio), false
    /// when it is again. Far ends that send no RTCP never raise it.
    /// </summary>
    event Action<bool>? TxLostChanged;

    /// <summary>An RTCP reception report on the SIP leg, for the page's diagnostics (see <see cref="QualitySample"/>).</summary>
    event Action<QualitySample>? Quality;

    /// <summary>The codecs, for the log: "audio OPUS/48000 PCMU/8000, video H264".</summary>
    string Describe();

    /// <summary>
    /// What the page is sent as the media starts: the offer for its own WebRTC connection
    /// (media-offer, answered by <see cref="SetPageAnswer"/>), or null when the media isn't the
    /// page's (media-native: the page draws the call, the app plays and sends it).
    /// </summary>
    Task<string?> PageOfferAsync();

    /// <summary>The page's answer to <see cref="PageOfferAsync"/>'s offer. False if there's no offer, or it was refused.</summary>
    bool SetPageAnswer(string sdp);

    /// <summary>A keypad tone to the far end as RFC 4733 telephone-events. False if there's no audio going to them yet.</summary>
    Task<bool> SendDtmfAsync(byte digit, int payloadType, int clockRate, int toneMs = 160);

    /// <summary>The call's far end has changed (a transfer, or a call taken over in place): video wants keyframes both ways.</summary>
    void FarEndChanged();
}

/// <summary>Makes a call's SIP media session and, once it's connected, the media on it. Set as <see cref="Phone"/> is made.</summary>
public interface ICallMediaFactory
{
    /// <summary>
    /// The SIP side's media session for a new call: WebRTC (<paramref name="webRtc"/>) for a
    /// browser phone, or RTP with SRTP offered best effort (<paramref name="srtp"/>) or required
    /// (<paramref name="requireSrtp"/>). With our codecs on it, video's too if <paramref name="offerVideo"/>.
    /// A WebRTC session's STUN and TURN servers are <paramref name="ice"/> (null for none: only this
    /// device's own addresses).
    /// </summary>
    RTPSession CreateSession(bool offerVideo, bool webRtc, bool srtp, bool requireSrtp, RTCConfiguration? ice);

    /// <summary>Adds our video codecs to a session: to add video to an audio call, or take theirs.</summary>
    void AddVideoTrack(RTPSession rtp);

    /// <summary>The media for a call that's connected (or has just had video added).</summary>
    ICallMedia Create(RTPSession rtp, Action<string> log);
}

/// <summary>
/// An RTCP reception report on the SIP leg, for the page's diagnostics. Dir "sent" is the far
/// end's report about a stream we send; "received" is our own report about their video (the
/// page measures received audio itself, but video is packetised again for it, so its loss
/// there isn't the SIP leg's). Loss is the fraction lost since the previous report; Lost is
/// the running total, worked out from the fractions (some stacks, SIPSorcery among them,
/// put the interval's loss rather than the cumulative one in the report). Round trip, for
/// "sent", from the LSR/DLSR fields when they echo our sender reports.
/// </summary>
public sealed record QualitySample(string Dir, string Kind, double LossPct, long Lost, double JitterMs, double? RttMs);
