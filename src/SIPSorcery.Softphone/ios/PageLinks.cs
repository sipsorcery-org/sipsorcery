using System.Net.NetworkInformation;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>The app's end of the page's peer connection (<see cref="PageVideo"/>).</summary>
public interface IPageLink : IDisposable
{
    /// <summary>For the log.</summary>
    string Name { get; }

    /// <summary>Makes the peer connection and its offer for the page.</summary>
    Task<string> CreateOfferAsync();

    /// <summary>The page's answer.</summary>
    void SetAnswer(string sdp);

    /// <summary>The app's side of it, for the log every 5 s; empty if the link logs its own.</summary>
    string Describe();
}

/// <summary>In a call: the desktop's relay, video only (the call's audio is native).</summary>
public sealed class RelayLink(SipCall call) : IPageLink
{
    private readonly MediaRelay _relay = new(call.Rtp, s => AppLog.Write($"relay: {s}"), relayAudio: false);

    public string Name => "relay";

    public Task<string> CreateOfferAsync()
    {
        AppLog.Write($"relay: {_relay.Describe()}");
        return _relay.CreateOfferAsync();
    }

    public void SetAnswer(string sdp) => _relay.SetAnswer(sdp);

    // The relay logs its own counts every 5 s.
    public string Describe() => "";

    public void Dispose() => _relay.Dispose();
}

/// <summary>
/// The link test's end of it: no call, the page's camera sent back to it as it arrives, so the
/// page shows its own camera having been through the app. It answers whether the link between
/// the app and its own web view forms (WebKit ignores loopback, so it's over the phone's own
/// Wi-Fi or cellular address) where a call to the desktop can't be made: on cellular alone, and
/// with the local network permission refused (PLAN.md phase 2a).
/// </summary>
public sealed class EchoLink : IPageLink
{
    private RTCPeerConnection? _pc;
    private long _frames, _keyframeAsks;
    private volatile uint _pageSsrc;

    /// <summary>The page's frames arriving in the app, and shown again in the page.</summary>
    public FrameTimes Frames { get; } = new();

    public string Name => "link test";

    public async Task<string> CreateOfferAsync()
    {
        var pc = new RTCPeerConnection(new RTCConfiguration { X_UseRtpFeedbackProfile = true });
        _pc = pc;
        pc.addTrack(new MediaStreamTrack(new List<VideoFormat> { SipCall.H264 }));
        pc.onconnectionstatechange += state =>
        {
            AppLog.Write($"link test: the app's side {state}");
            if (state == RTCPeerConnectionState.connected) AskForKeyframe();
        };
        pc.OnRtpPacketReceived += (_, kind, pkt) =>
        {
            if (kind == SDPMediaTypesEnum.video) _pageSsrc = pkt.Header.SyncSource;
        };
        pc.OnVideoFrameReceived += (_, ts, frame, _) =>
        {
            Frames.Arrived(ts);
            Interlocked.Increment(ref _frames);
            pc.SendVideoAt(ts, frame);
        };
        // The page decoding what we send it back asks us for a keyframe: ask its encoder.
        pc.OnReceiveReport += (_, _, report) =>
        {
            if (report.FeedbackMessages.Any(f => f.Header.PacketType == RTCPReportTypesEnum.PSFB &&
                f.Header.PayloadFeedbackMessageType is PSFBFeedbackTypesEnum.PLI or PSFBFeedbackTypesEnum.FIR))
            {
                Interlocked.Increment(ref _keyframeAsks);
                AskForKeyframe();
            }
        };
        var offer = pc.createOffer();
        await pc.setLocalDescription(offer);
        return offer.sdp;
    }

    private void AskForKeyframe()
    {
        if (_pc is not { } pc || pc.VideoLocalTrack == null) return;
        uint ssrc = _pageSsrc != 0 ? _pageSsrc : pc.VideoRemoteTrack?.Ssrc ?? 0;
        if (ssrc == 0) return;
        pc.SendRtcpFeedback(SDPMediaTypesEnum.video, new RTCPFeedback(pc.VideoLocalTrack.Ssrc, ssrc, PSFBFeedbackTypesEnum.PLI));
    }

    public void SetAnswer(string sdp)
    {
        var result = _pc?.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = sdp });
        if (result != SetDescriptionResultEnum.OK) AppLog.Write($"link test: the page's answer was refused: {result}");
    }

    public string Describe() =>
        $"the app got {Interlocked.Read(ref _frames)} frames from the page and sent them back; {Interlocked.Read(ref _keyframeAsks)} keyframe requests";

    public void Dispose()
    {
        try { _pc?.close(); } catch { }
        _pc = null;
    }
}

/// <summary>
/// The link test, from the screen: the page with <see cref="EchoLink"/>, its readings to the log
/// every 5 s, and the network it was tried on (which interfaces are up, and whether the local
/// network is allowed).
/// </summary>
public sealed class LinkTest : IDisposable
{
    private readonly EchoLink _echo = new();
    private readonly NSTimer _timer;

    public PageVideo Page { get; }

    public LinkTest()
    {
        AppLog.Write("link test: the page's camera through the app and back, no call");
        LogNetwork();
        LocalNetwork.Check("link test");
        Page = new PageVideo(() => _echo, _echo.Frames);
        Page.Start();
        _timer = NSTimer.CreateRepeatingScheduledTimer(5, _ =>
        {
            AppLog.Write($"link test: {_echo.Frames.TakeWindow()}");
            AppLog.Write($"link test: {Page.Describe()}");
        });
    }

    // Which networks the phone has: Wi-Fi (en0), cellular (pdp_ip0), and the rest.
    private static void LogNetwork()
    {
        try
        {
            var up = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(ni => (ni.Name, Addresses: ni.GetIPProperties().UnicastAddresses.Select(a => a.Address).Where(a => !a.IsIPv6LinkLocal).ToList()))
                .Where(x => x.Addresses.Count > 0)
                .Select(x => $"{x.Name} {string.Join(" ", x.Addresses)}");
            AppLog.Write($"link test: networks up: {string.Join("; ", up)}");
        }
        catch (Exception ex)
        {
            AppLog.Write($"link test: couldn't list the networks: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _timer.Invalidate();
        AppLog.Write($"link test: ended: {_echo.Frames.DescribeCall()}; {_echo.Describe()}");
        Page.Dispose();
    }
}
