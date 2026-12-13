using System.Net;
using AVFoundation;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Whether a call has video. Video is native: phase 2's spike decided it (PLAN.md section 2), since
/// a page in a WKWebView can't link to the app on cellular alone. The page path, 2a, is in the
/// history of PR 2001. The call's audio is native under CallKit either way.
/// </summary>
public enum VideoMode { Off, Native }

/// <summary>A call's video as it's done (now only <see cref="NativeVideo"/>).</summary>
public interface IVideoPath : IDisposable
{
    /// <summary>Their video, with ours in a corner.</summary>
    UIView View { get; }

    /// <summary>Starts it. On the main thread, once the call's answered with video.</summary>
    void Start();

    /// <summary>Sends our camera. Off sends nothing.</summary>
    bool CameraOn { get; set; }

    /// <summary>Shows our camera in the corner while it's on. What's sent doesn't change.</summary>
    bool SelfView { get; set; }

    /// <summary>The app's on screen again: their video comes back from Picture in Picture.</summary>
    void BackOnScreen();

    /// <summary>How it's going, for the log every 5 s.</summary>
    string Describe();
}

/// <summary>
/// A call's video, and what's measured of it: their
/// frames arriving, each one's time from arriving to being shown, the audio's from arriving to
/// being heard (<see cref="FrameTimes"/>), and the desktop's clock (<see cref="DesktopClock"/>),
/// shown beside their video for the glass-to-glass delay. All of it goes to the log every 5 s
/// and, for the whole call, at its end.
/// </summary>
public sealed class VideoCall : IDisposable
{
    private readonly NativeCallMedia _media;
    private readonly Action<IPEndPoint, uint, byte[], VideoFormat> _onFrame;
    private readonly Action<IPEndPoint, SDPMediaTypesEnum, RTCPCompoundPacket> _onReport;
    private readonly NSTimer _timer;
    private int _ticks;
    private bool _disposed;

    public VideoMode Mode { get; }
    public IVideoPath Path { get; }
    public DesktopClock Clock { get; } = new();
    public FrameTimes Frames { get; } = new();

    /// <summary>The video of <paramref name="media"/>'s call. On the main thread, once it's connected with video.</summary>
    public VideoCall(NativeCallMedia media, VideoMode mode)
    {
        _media = media;
        Mode = mode;
        // Before the path's own handlers, so a frame's arrival is noted before it's decoded.
        _onFrame = (_, ts, _, _) => Frames.Arrived(ts);
        _onReport = (_, _, report) =>
        {
            if (report.SenderReport is { } sr) Clock.OnSenderReport(sr.NtpTimestamp);
        };
        media.Session.OnVideoFrameReceived += _onFrame;
        media.Session.OnReceiveReport += _onReport;

        Path = mode switch
        {
            VideoMode.Native => new NativeVideo(media.Session, Frames),
            _ => throw new ArgumentException($"no video path for {mode}"),
        };
        AppLog.Write($"video: {Describe(mode)}");
        _timer = NSTimer.CreateRepeatingScheduledTimer(1, _ => Tick());
    }

    public static string Describe(VideoMode mode) => mode switch
    {
        VideoMode.Native => "native: VideoToolbox, a display layer and Picture in Picture",
        _ => "none",
    };

    public void Start() => Path.Start();

    // Each second the audio's delay; every 5 s the line for the log.
    private void Tick()
    {
        if (_disposed) return;
        if (_media.CallAudio is { Live: true, Playout: var playout })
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
        _media.Session.OnVideoFrameReceived -= _onFrame;
        _media.Session.OnReceiveReport -= _onReport;
        AppLog.Write($"video for the call ({Describe(Mode)}): {Frames.DescribeCall()}; the desktop's clock {Clock.Describe()}");
        try { Path.Dispose(); }
        catch (Exception ex) { AppLog.Write($"video: stopping it: {ex.GetType().Name}: {ex.Message}"); }
    }
}
