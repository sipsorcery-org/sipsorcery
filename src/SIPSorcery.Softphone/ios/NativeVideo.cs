using System.Diagnostics;
using AVFoundation;
using AVKit;
using CoreAnimation;
using CoreGraphics;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// A call's video done natively (phase 2b, PLAN.md section 2): theirs decoded by VideoToolbox
/// and shown on an <see cref="AVSampleBufferDisplayLayer"/> (<see cref="NativeReceive"/>), ours
/// from the camera through VideoToolbox's encoder (<see cref="NativeSend"/>), with our camera in
/// a corner, and Picture in Picture: leaving the app during the call moves their video into a
/// floating window (<see cref="AVPictureInPictureVideoCallViewController"/>), and the camera
/// carries on there if iOS allows the app multitasking camera access.
/// </summary>
public sealed class NativeVideo : IVideoPath
{
    private readonly NativeReceive _receive;
    private readonly NativeSend _send;
    private readonly CallView _view;
    private readonly LayerView _theirs;
    private readonly AVPictureInPictureVideoCallViewController? _pipContent;
    private readonly AVPictureInPictureController? _pip;
    private readonly PipDelegate? _pipDelegate;
    private readonly Stopwatch _window = Stopwatch.StartNew();
    private string _pipState = "not started";
    private int _pipStarts;

    public UIView View => _view;

    public bool CameraOn
    {
        get => _send.On;
        set
        {
            _send.On = value;
            ShowOurs();
        }
    }

    public bool SelfView
    {
        get => _selfView;
        set
        {
            _selfView = value;
            ShowOurs();
        }
    }
    private bool _selfView = true;

    private void ShowOurs() => _view.Ours.Hidden = !(_send.On && _selfView);

    /// <summary>On the main thread, once the call's answered with video.</summary>
    public NativeVideo(SIPSorcery.Net.RTPSession rtp, FrameTimes frames)
    {
        var display = new AVSampleBufferDisplayLayer { VideoGravity = AVPlayerLayer.GravityResizeAspect, BackgroundColor = UIColor.Black.CGColor };
        _theirs = new LayerView(display);
        _send = new NativeSend(rtp);
        _view = new CallView(_theirs, new LayerView(_send.Preview));
        _receive = new NativeReceive(rtp, frames, display, Sized);

        if (AVPictureInPictureController.IsPictureInPictureSupported)
        {
            _pipContent = new AVPictureInPictureVideoCallViewController { PreferredContentSize = new CGSize(1280, 720) };
            _pipContent.View!.BackgroundColor = UIColor.Black;
            _pip = new AVPictureInPictureController(new AVPictureInPictureControllerContentSource(_view, _pipContent))
            {
                CanStartPictureInPictureAutomaticallyFromInline = true,
            };
            _pipDelegate = new PipDelegate(this);
            _pip.Delegate = _pipDelegate;
            AppLog.Write("native video: Picture in Picture on leaving the app");
        }
        else
        {
            AppLog.Write("native video: Picture in Picture isn't supported here");
        }
    }

    public void Start() { }

    /// <summary>
    /// iOS closes Picture in Picture when the app comes back from the home screen, but not always
    /// after the phone's been locked: 28.1's window stayed up over the app, unlocked and opened again
    /// (from the icon, or the camera button on CallKit's screen), until the call ended, and the
    /// call's own view stayed black. So the app closes it itself.
    /// </summary>
    public void BackOnScreen()
    {
        if (_pip is { PictureInPictureActive: true })
        {
            AppLog.Write("native video: back on screen with Picture in Picture up, closing it");
            _pip.StopPictureInPicture();
        }
        else if (_pipState != "starting" && _theirs.Superview != _view)
        {
            // Not in Picture in Picture (nor on its way), but their video never came back from its window.
            FromPip();
        }
    }

    // Their picture's size, for Picture in Picture's window.
    private void Sized(int width, int height)
    {
        AppLog.Write($"native video: their picture {width}x{height}");
        if (_pipContent != null && width > 0 && height > 0) _pipContent.PreferredContentSize = new CGSize(width, height);
    }

    public string Describe()
    {
        double seconds = Math.Max(0.001, _window.Elapsed.TotalSeconds);
        _window.Restart();
        var pip = _pip == null ? "none" : $"{_pipState}{(_pip.PictureInPicturePossible ? "" : ", not possible now")}";
        return $"{_receive.Describe(seconds)}; {_send.Describe(seconds)}; Picture in Picture {pip} ({_pipStarts} times)";
    }

    public void Dispose()
    {
        if (_pip is { PictureInPictureActive: true }) _pip.StopPictureInPicture();
        _receive.Dispose();
        _send.Dispose();
        _view.RemoveFromSuperview();
        _theirs.RemoveFromSuperview();
    }

    // Their video into Picture in Picture's window while it's up, and back after.
    private void ToPip()
    {
        if (_pipContent?.View is not { } window) return;
        _theirs.RemoveFromSuperview();
        _theirs.Frame = window.Bounds;
        _theirs.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
        window.AddSubview(_theirs);
    }

    private void FromPip()
    {
        _theirs.RemoveFromSuperview();
        _view.InsertSubview(_theirs, 0);
        _view.SetNeedsLayout();
    }

    private sealed class PipDelegate(NativeVideo owner) : AVPictureInPictureControllerDelegate
    {
        public override void WillStartPictureInPicture(AVPictureInPictureController pictureInPictureController)
        {
            owner._pipState = "starting";
            owner.ToPip();
        }

        public override void DidStartPictureInPicture(AVPictureInPictureController pictureInPictureController)
        {
            owner._pipState = "showing";
            owner._pipStarts++;
            AppLog.Write("native video: Picture in Picture started");
        }

        public override void FailedToStartPictureInPicture(AVPictureInPictureController pictureInPictureController, NSError error)
        {
            owner._pipState = $"failed ({error.LocalizedDescription})";
            owner.FromPip();
            AppLog.Write($"native video: Picture in Picture didn't start: {error.LocalizedDescription}");
        }

        public override void DidStopPictureInPicture(AVPictureInPictureController pictureInPictureController)
        {
            owner._pipState = "stopped";
            owner.FromPip();
            AppLog.Write("native video: Picture in Picture stopped");
        }

        public override void RestoreUserInterfaceForPictureInPicture(AVPictureInPictureController pictureInPictureController, Action<bool> completionHandler) =>
            completionHandler(true);
    }

    /// <summary>A view showing one layer, kept the view's size.</summary>
    private sealed class LayerView : UIView
    {
        private readonly CALayer _content;

        public LayerView(CALayer content)
        {
            _content = content;
            BackgroundColor = UIColor.Black;
            Layer.AddSublayer(content);
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            CATransaction.Begin();
            CATransaction.DisableActions = true;
            _content.Frame = Bounds;
            CATransaction.Commit();
        }
    }

    /// <summary>Their video filling it, ours in the bottom right corner, portrait.</summary>
    private sealed class CallView : UIView
    {
        private readonly UIView _theirs;

        public UIView Ours { get; }

        public CallView(UIView theirs, UIView ours)
        {
            _theirs = theirs;
            Ours = ours;
            BackgroundColor = UIColor.Black;
            ours.Layer.CornerRadius = 6;
            ours.ClipsToBounds = true;
            AddSubview(theirs);
            AddSubview(ours);
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            var b = Bounds;
            if (_theirs.Superview == this) _theirs.Frame = b;
            nfloat h = b.Height * 0.42f, w = h * 9 / 16;
            Ours.Frame = new CGRect(b.Right - w - 8, b.Bottom - h - 8, w, h);
        }
    }
}
