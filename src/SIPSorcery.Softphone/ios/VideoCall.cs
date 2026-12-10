using System.Net;
using AVFoundation;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Where a call's video goes, phase 2's spike (PLAN.md section 7): none; through the desktop's
/// relay to a page in a WKWebView (2a), which captures, encodes, decodes and shows it; or native
/// (2b). The call's audio is native under CallKit whichever it is.
/// </summary>
public enum VideoMode { Off, Page, Native }

/// <summary>One way of doing a call's video.</summary>
public interface IVideoPath : IDisposable
{
    /// <summary>Their video, with ours in a corner.</summary>
    UIView View { get; }

    /// <summary>Starts it. On the main thread, once the call's answered with video.</summary>
    void Start();

    /// <summary>Sends our camera. Off sends nothing.</summary>
    bool CameraOn { get; set; }

    /// <summary>How it's going, for the log every 5 s.</summary>
    string Describe();
}

/// <summary>
/// A call's video, whichever way it's done, and what's measured the same way for both: their
/// frames arriving, each one's time from arriving to being shown, the audio's from arriving to
/// being heard (<see cref="FrameTimes"/>), and the desktop's clock (<see cref="DesktopClock"/>),
/// shown beside their video for the glass-to-glass delay. All of it goes to the log every 5 s
/// and, for the whole call, at its end.
/// </summary>
public sealed class VideoCall : IDisposable
{
    private readonly SipCall _call;
    private readonly Action<IPEndPoint, uint, byte[], VideoFormat> _onFrame;
    private readonly Action<IPEndPoint, SDPMediaTypesEnum, RTCPCompoundPacket> _onReport;
    private readonly NSTimer _timer;
    private int _ticks;
    private bool _disposed;

    public VideoMode Mode { get; }
    public IVideoPath Path { get; }
    public DesktopClock Clock { get; } = new();
    public FrameTimes Frames { get; } = new();

    public VideoCall(SipCall call, VideoMode mode)
    {
        _call = call;
        Mode = mode;
        // Before the path's own handlers, so a frame's arrival is noted before the relay passes it on.
        _onFrame = (_, ts, _, _) => Frames.Arrived(ts);
        _onReport = (_, _, report) =>
        {
            if (report.SenderReport is { } sr) Clock.OnSenderReport(sr.NtpTimestamp);
        };
        call.Rtp.OnVideoFrameReceived += _onFrame;
        call.Rtp.OnReceiveReport += _onReport;

        Path = mode switch
        {
            VideoMode.Page => new PageVideo(() => new RelayLink(call), Frames),
            VideoMode.Native => new NativeVideo(call, Frames),
            _ => throw new ArgumentException($"no video path for {mode}"),
        };
        AppLog.Write($"video: {Describe(mode)}");
        _timer = NSTimer.CreateRepeatingScheduledTimer(1, _ => Tick());
    }

    public static string Describe(VideoMode mode) => mode switch
    {
        VideoMode.Page => "through the relay to a page in a WKWebView (2a)",
        VideoMode.Native => "native: VideoToolbox, a display layer and Picture in Picture (2b)",
        _ => "none",
    };

    public void Start() => Path.Start();

    // Each second the audio's delay; every 5 s the line for the log.
    private void Tick()
    {
        if (_disposed) return;
        if (_call.Playout is { } playout)
        {
            var session = AVAudioSession.SharedInstance();
            Frames.AudioDelay(playout.LevelMs + (session.OutputLatency + session.IOBufferDuration) * 1000);
        }
        if (++_ticks % 5 != 0) return;
        AppLog.Write($"video: {Frames.TakeWindow()}");
        try
        {
            AppLog.Write($"video {Mode.ToString().ToLowerInvariant()}: {Path.Describe()}");
        }
        catch (Exception ex)
        {
            AppLog.Write($"video {Mode.ToString().ToLowerInvariant()}: couldn't describe it: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Invalidate();
        _call.Rtp.OnVideoFrameReceived -= _onFrame;
        _call.Rtp.OnReceiveReport -= _onReport;
        AppLog.Write($"video for the call ({Describe(Mode)}): {Frames.DescribeCall()}; the desktop's clock {Clock.Describe()}");
        try { Path.Dispose(); }
        catch (Exception ex) { AppLog.Write($"video: stopping it: {ex.GetType().Name}: {ex.Message}"); }
    }
}
