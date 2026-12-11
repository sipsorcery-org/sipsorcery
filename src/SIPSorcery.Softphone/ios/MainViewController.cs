using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using SIPSorcery.SIP;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Phase 1's one screen: an address, Call and End, Mute and Speaker, the codec to offer and the
/// test tone, how the call is going, the app's readings, and its log, with Share log to send the
/// log file (the way to see what happened on the phone without a debugger).
/// </summary>
public class MainViewController : UIViewController
{
    private const string AddressKey = "address";
    private const int MaxLogChars = 150_000;

    private readonly ConcurrentQueue<string> _pending = new();
    private UITextField _address = null!;
    private UIButton _call = null!, _end = null!, _share = null!, _bench = null!, _mute = null!, _speaker = null!;
    private UISegmentedControl _codec = null!, _videoMode = null!;
    private UISwitch _tone = null!, _clockSwitch = null!;
    // Phase 2's video: their picture, our camera's button, and the
    // desktop's clock beside it for screenshots (DesktopClock).
    private UIView _videoPanel = null!, _videoRow = null!;
    private UIButton _camera = null!;
    private UILabel _clock = null!;
    private IVideoPath? _shownPath;
    private DesktopClock? _shownClock;
    private CoreAnimation.CADisplayLink? _clockLink;
    private bool? _shownMuted, _shownSpeaker;
    // What the controls and status show, so the timer's four updates a second during a call change
    // only what changed: setting a button's state again, even to the same value, costs the main
    // thread a layout and UIKit an animation.
    private (bool InCall, bool Live)? _shownControls;
    private string? _shownStatus;
    private bool _atEar;
    private UILabel _status = null!, _readings = null!;
    private UITextView _log = null!;
    private NSTimer? _timer;
    private volatile bool _stale;
    private UIStringAttributes _logAttributes = null!;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.SystemBackground;

        var title = new UILabel
        {
            Text = "Softphone",
            Font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Title2)!,
            AdjustsFontForContentSizeCategory = true,
        };
        var version = new UILabel
        {
            Text = $"{Info("CFBundleShortVersionString")} ({Info("CFBundleVersion")}) · SIPSorcery {LibraryVersion()} · {RuntimeCheck.Short}",
            Font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Caption1)!,
            TextColor = UIColor.SecondaryLabel,
            AdjustsFontForContentSizeCategory = true,
        };
        _share = Button("Share log", UIColor.SystemBlue, filled: false);
        _share.TouchUpInside += (_, _) => ShareLog();
        _bench = Button("Bench", UIColor.SystemBlue, filled: false);
        _bench.TouchUpInside += (_, _) => RunBench();
        var titles = new UIStackView([title, version]) { Axis = UILayoutConstraintAxis.Vertical, Spacing = 2 };
        var actions = new UIStackView([_bench, _share]) { Axis = UILayoutConstraintAxis.Horizontal, Spacing = 0 };
        var header = new UIStackView([titles, actions]) { Axis = UILayoutConstraintAxis.Horizontal, Alignment = UIStackViewAlignment.Center, Distribution = UIStackViewDistribution.EqualSpacing };

        _address = new UITextField
        {
            Placeholder = "sip:192.168.1.20:5060",
            Text = NSUserDefaults.StandardUserDefaults.StringForKey(AddressKey) ?? "",
            BorderStyle = UITextBorderStyle.RoundedRect,
            KeyboardType = UIKeyboardType.Url,
            AutocapitalizationType = UITextAutocapitalizationType.None,
            AutocorrectionType = UITextAutocorrectionType.No,
            SpellCheckingType = UITextSpellCheckingType.No,
            ReturnKeyType = UIReturnKeyType.Go,
            ClearButtonMode = UITextFieldViewMode.WhileEditing,
            Font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Body)!,
            AdjustsFontForContentSizeCategory = true,
        };
        _address.ShouldReturn = _ =>
        {
            StartCall();
            return true;
        };

        _call = Button("Call", UIColor.SystemGreen, filled: true);
        _call.TouchUpInside += (_, _) => StartCall();
        _end = Button("End", UIColor.SystemRed, filled: true);
        _end.TouchUpInside += (_, _) => Phone.Shared.End();
        var buttons = new UIStackView([_call, _end]) { Axis = UILayoutConstraintAxis.Horizontal, Spacing = 12, Distribution = UIStackViewDistribution.FillEqually };

        _mute = UIButton.GetButton(Toggle("Mute", false), primaryAction: null);
        _mute.TouchUpInside += (_, _) => Phone.Shared.SetMuted(!Phone.Shared.Muted);
        _speaker = UIButton.GetButton(Toggle("Speaker", false), primaryAction: null);
        _speaker.TouchUpInside += (_, _) => Phone.Shared.SetSpeaker(!Phone.Shared.SpeakerOn);
        var callButtons = new UIStackView([_mute, _speaker]) { Axis = UILayoutConstraintAxis.Horizontal, Spacing = 12, Distribution = UIStackViewDistribution.FillEqually };

        // What to offer (the desktop sends the first it has), and a beep in place of the microphone.
        _codec = new UISegmentedControl();
        _codec.InsertSegment("G.711", 0, false);
        _codec.InsertSegment("G.722", 1, false);
        _codec.SelectedSegment = Phone.Shared.PreferG722 ? 1 : 0;
        _codec.ValueChanged += (_, _) => Phone.Shared.PreferG722 = _codec.SelectedSegment == 1;
        _tone = new UISwitch { On = Phone.Shared.TestTone };
        _tone.ValueChanged += (_, _) => Phone.Shared.TestTone = _tone.On;
        var toneLabel = new UILabel
        {
            Text = "Test tone",
            Font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Subheadline)!,
            AdjustsFontForContentSizeCategory = true,
        };
        var toneRow = new UIStackView([toneLabel, _tone]) { Axis = UILayoutConstraintAxis.Horizontal, Spacing = 8, Alignment = UIStackViewAlignment.Center };
        var options = new UIStackView([_codec, toneRow]) { Axis = UILayoutConstraintAxis.Horizontal, Alignment = UIStackViewAlignment.Center, Distribution = UIStackViewDistribution.EqualSpacing };

        // Video on the next call, and which way (PLAN.md phase 2).
        _videoMode = new UISegmentedControl();
        _videoMode.InsertSegment("Audio only", 0, false);
        _videoMode.InsertSegment("Video", 1, false);
        _videoMode.SelectedSegment = (int)Phone.Shared.VideoMode;
        _videoMode.ValueChanged += (_, _) =>
        {
            Phone.Shared.VideoMode = (VideoMode)(int)_videoMode.SelectedSegment;
            AppLog.Write($"next call: {(Phone.Shared.VideoMode == VideoMode.Off ? "audio only" : $"video {VideoCall.Describe(Phone.Shared.VideoMode)}")}");
        };

        _videoPanel = new UIView { BackgroundColor = UIColor.Black, ClipsToBounds = true, Hidden = true };
        _videoPanel.Layer.CornerRadius = 8;
        _camera = UIButton.GetButton(Toggle("Camera", true), primaryAction: null);
        _camera.TouchUpInside += (_, _) =>
        {
            if (_shownPath is not { } path) return;
            path.CameraOn = !path.CameraOn;
            AppLog.Write(path.CameraOn ? "video: camera on" : "video: camera off");
            _camera.Configuration = Toggle("Camera", path.CameraOn);
        };
        _clockSwitch = new UISwitch { On = false };
        _clockSwitch.ValueChanged += (_, _) => ShowClock(_clockSwitch.On);
        _clock = new UILabel
        {
            Text = "Desktop clock",
            Font = UIFont.MonospacedDigitSystemFontOfSize(17, UIFontWeight.Semibold)!,
            AdjustsFontSizeToFitWidth = true,
        };
        _videoRow = new UIStackView([_camera, _clockSwitch, _clock]) { Axis = UILayoutConstraintAxis.Horizontal, Spacing = 10, Alignment = UIStackViewAlignment.Center, Hidden = true };

        _status = new UILabel
        {
            Font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Headline)!,
            AdjustsFontForContentSizeCategory = true,
            Lines = 0,
        };
        _readings = new UILabel
        {
            Text = " ",
            Font = UIFont.GetMonospacedSystemFont(12, UIFontWeight.Regular)!,
            TextColor = UIColor.SecondaryLabel,
            Lines = 0,
        };

        var logFont = UIFont.GetMonospacedSystemFont(10, UIFontWeight.Regular)!;
        _logAttributes = new UIStringAttributes { Font = logFont, ForegroundColor = UIColor.Label };
        // TextKit 1 with non-contiguous layout, so adding lines lays out only the end of the log.
        // In build 1 (TextKit 2) every addition cost about 130 ms of CPU, as much as loading the
        // whole log: 13 points on the readings every 5 s in a call.
        _log = UITextView.GetTextView(usingTextLayoutManager: false);
        _log.Editable = false;
        _log.Font = logFont;
        _log.BackgroundColor = UIColor.SecondarySystemBackground;
        _log.TextContainerInset = new UIEdgeInsets(6, 4, 6, 4);
        _log.LayoutManager.AllowsNonContiguousLayout = true;
        _log.Layer.CornerRadius = 8;

        var stack = new UIStackView([header, _address, buttons, callButtons, options, _videoMode, _status, _readings, _videoPanel, _videoRow, _log])
        {
            Axis = UILayoutConstraintAxis.Vertical,
            Spacing = 10,
            TranslatesAutoresizingMaskIntoConstraints = false,
        };
        stack.SetCustomSpacing(4, _status);
        View.AddSubview(stack);

        var margins = View.LayoutMarginsGuide;
        NSLayoutConstraint.ActivateConstraints(
        [
            stack.TopAnchor.ConstraintEqualTo(View.SafeAreaLayoutGuide.TopAnchor, 8),
            stack.LeadingAnchor.ConstraintEqualTo(margins.LeadingAnchor),
            stack.TrailingAnchor.ConstraintEqualTo(margins.TrailingAnchor),
            stack.BottomAnchor.ConstraintEqualTo(View.KeyboardLayoutGuide.TopAnchor, -8),
            _call.HeightAnchor.ConstraintGreaterThanOrEqualTo(44),
        ]);
        // The test pattern is 16:9. Not required, so the stack can fold the panel away when hidden.
        var aspect = _videoPanel.HeightAnchor.ConstraintEqualTo(_videoPanel.WidthAnchor, 9f / 16f);
        aspect.Priority = 999;
        aspect.Active = true;

        AppLog.LineAdded += line =>
        {
            _pending.Enqueue(line);
            // While the screen isn't shown, don't pile up lines: they're in AppLog already.
            if (_pending.Count > 2000)
            {
                _pending.Clear();
                _stale = true;
            }
        };
        Phone.Shared.Changed += () => BeginInvokeOnMainThread(UpdateState);
        NSNotificationCenter.DefaultCenter.AddObserver(UIDevice.ProximityStateDidChangeNotification, _ =>
            AppLog.Detail(UIDevice.CurrentDevice.ProximityState ? "ui: at the ear, so the screen's off" : "ui: away from the ear, so the screen's on"));
        if (Phone.Shared.Readings is { } readings)
            readings.Updated += line =>
            {
                if (Readings.Place == "on screen") BeginInvokeOnMainThread(() => _readings.Text = line);
            };

        LoadLog();
        UpdateState();
        _timer = NSTimer.CreateRepeatingScheduledTimer(0.25, _ => Tick());
    }

    private void StartCall()
    {
        var address = _address.Text?.Trim() ?? "";
        if (address.Length == 0)
        {
            AppLog.Write("Type the address to call first: the desktop softphone shows it on its home screen (\"Direct calls reach you at …\").");
            return;
        }
        _address.ResignFirstResponder();
        NSUserDefaults.StandardUserDefaults.SetString(address, AddressKey);
        Phone.Shared.Start(address);
    }

    private void UpdateState()
    {
        var call = Phone.Shared.Call;
        bool inCall = Phone.Shared.InCall;
        // Only when the call's video starts or stops (ShowVideo does nothing otherwise).
        var video = Phone.Shared.Video;
        ShowVideo(video?.Path, video?.Clock);
        bool live = call is { State: not CallState.Ended };
        if (_shownControls != (inCall, live))
        {
            _shownControls = (inCall, live);
            _call.Enabled = !inCall;
            _end.Enabled = inCall;
            _address.Enabled = !inCall;
            _codec.Enabled = !inCall;
            _videoMode.Enabled = !inCall;
            _mute.Enabled = live;
            _speaker.Enabled = live;
        }
        bool muted = Phone.Shared.Muted && live, speaker = Phone.Shared.SpeakerOn && live;
        // On the earpiece the phone goes to an ear, where a cheek would press Mute or End: the
        // proximity sensor turns the screen (and its touches) off there, as in the Phone app.
        bool atEar = live && Phone.Shared.OnReceiver;
        if (_atEar != atEar)
        {
            _atEar = atEar;
            var device = UIDevice.CurrentDevice;
            device.ProximityMonitoringEnabled = atEar;
            AppLog.Detail(atEar
                ? (device.ProximityMonitoringEnabled ? "ui: the proximity sensor's on (the call's on the earpiece)" : "ui: no proximity sensor")
                : "ui: the proximity sensor's off");
        }
        if (_shownMuted != muted)
        {
            _shownMuted = muted;
            _mute.Configuration = Toggle(muted ? "Muted" : "Mute", muted);
        }
        if (_shownSpeaker != speaker)
        {
            _shownSpeaker = speaker;
            _speaker.Configuration = Toggle("Speaker", speaker);
        }
        string status = call == null ? "Ready" : call.State switch
        {
            CallState.Calling => $"Calling {call.Destination}…",
            CallState.Ringing => "Ringing…",
            CallState.Connected => $"Connected {Duration(call)} · {call.Format?.FormatName} · {(call.Srtp ? "SRTP" : "not encrypted")}",
            _ => $"Ended: {call.EndReason}",
        };
        if (status != _shownStatus)
        {
            _shownStatus = status;
            _status.Text = status;
        }
    }

    // Puts a call's video in the panel, or takes it away.
    private void ShowVideo(IVideoPath? path, DesktopClock? clock)
    {
        if (path == _shownPath) return;
        _shownPath?.View.RemoveFromSuperview();
        _shownPath = path;
        _shownClock = clock;
        _videoPanel.Hidden = _videoRow.Hidden = path == null;
        if (path == null)
        {
            ShowClock(false);
            return;
        }
        var view = path.View;
        view.Frame = _videoPanel.Bounds;
        view.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
        _videoPanel.AddSubview(view);
        _camera.Configuration = Toggle("Camera", path.CameraOn);
        ShowClock(_clockSwitch.On);
    }

    // The desktop's clock, every screen refresh while it's switched on: a screenshot then shows
    // it beside the test pattern's clock in their video, and the difference is the delay. Off,
    // it costs nothing, so the CPU readings aren't taken with it on.
    private void ShowClock(bool on)
    {
        _clockLink?.Invalidate();
        _clockLink = null;
        if (!on || _shownClock is not { } clock)
        {
            _clock.Text = "Desktop clock";
            _clock.TextColor = UIColor.SecondaryLabel;
            return;
        }
        _clock.TextColor = UIColor.Label;
        _clockLink = CoreAnimation.CADisplayLink.Create(() =>
        {
            _clock.Text = clock.DesktopNow is { } now ? now.ToString("HH:mm:ss.fff") : "no RTCP from it yet";
        });
        _clockLink.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

    private static string Duration(SipCall call) =>
        call.ConnectedAt is { } at ? (DateTime.Now - at).ToString(@"m\:ss") : "";

    // Four times a second: new log lines and the call's time, while the screen is shown.
    private void Tick()
    {
        if (UIApplication.SharedApplication.ApplicationState == UIApplicationState.Background) return;
        if (_stale)
        {
            LoadLog();
            return;
        }
        if (Phone.Shared.Call is { State: CallState.Connected }) UpdateState();
        if (_pending.IsEmpty) return;
        var text = new System.Text.StringBuilder();
        while (_pending.TryDequeue(out var line)) text.Append(line).Append('\n');
        Append(text.ToString());
    }

    private void LoadLog()
    {
        _stale = false;
        _pending.Clear();
        _log.TextStorage.SetString(new NSAttributedString("", _logAttributes));
        var lines = AppLog.Lines();
        Append(string.Join('\n', lines.TakeLast(800)) + (lines.Length > 0 ? "\n" : ""));
    }

    private void Append(string text)
    {
        long start = Stopwatch.GetTimestamp();
        bool atBottom = _log.ContentOffset.Y >= _log.ContentSize.Height - _log.Bounds.Height - 60;
        var storage = _log.TextStorage;
        storage.BeginEditing();
        storage.Append(new NSAttributedString(text, _logAttributes));
        if (storage.Length > MaxLogChars) storage.DeleteRange(new NSRange(0, storage.Length - MaxLogChars * 2 / 3));
        storage.EndEditing();
        var edited = Stopwatch.GetElapsedTime(start);
        if (atBottom) _log.ScrollRangeToVisible(new NSRange(storage.Length, 0));
        // What showing the log costs, for the readings: to the file only, so it doesn't add to itself.
        var took = Stopwatch.GetElapsedTime(start);
        if (took.TotalMilliseconds >= 10)
            AppLog.Detail($"ui: the log view took {took.TotalMilliseconds:0} ms to add {text.Length} characters " +
                $"({edited.TotalMilliseconds:0} ms to edit, the rest to scroll; {storage.Length} characters in all)");
    }

    // Times each piece of the call's audio work on its own (Bench.cs), off the main thread; a
    // few seconds. Not during a call, which it would compete with.
    private void RunBench()
    {
        if (Phone.Shared.InCall)
        {
            AppLog.Write("bench: end the call first");
            return;
        }
        _bench.Enabled = false;
        AppLog.Write("bench: running (a few seconds)…");
        Task.Run(() =>
        {
            try
            {
                foreach (var line in Bench.Run(LocalNetwork.Target()?.Target)) AppLog.Write(line);
            }
            catch (Exception ex)
            {
                AppLog.Write($"bench: failed: {ex.GetType().Name}: {ex.Message}");
            }
            if (RuntimeCheck.Flush() is { } runtime) AppLog.Write(runtime);
            BeginInvokeOnMainThread(() => _bench.Enabled = true);
        });
    }

    private void ShareLog()
    {
        try
        {
            var path = AppLog.SnapshotForSharing(Path.Combine(Path.GetTempPath(), "share"), $"{Info("CFBundleShortVersionString")}-{Info("CFBundleVersion")}");
            if (path == null)
            {
                AppLog.Write("No log file to share.");
                return;
            }
            var share = new UIActivityViewController([NSUrl.FromFilename(path)], null);
            if (share.PopoverPresentationController is { } popover) popover.SourceView = _share;
            PresentViewController(share, true, null);
        }
        catch (Exception ex)
        {
            AppLog.Write($"Couldn't share the log: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // Mute and Speaker: grey when off, orange when on.
    private static UIButtonConfiguration Toggle(string title, bool on)
    {
        var config = on ? UIButtonConfiguration.FilledButtonConfiguration : UIButtonConfiguration.GrayButtonConfiguration;
        config.Title = title;
        if (on) config.BaseBackgroundColor = UIColor.SystemOrange;
        config.CornerStyle = UIButtonConfigurationCornerStyle.Large;
        return config;
    }

    private static UIButton Button(string title, UIColor colour, bool filled) =>
        UIButton.GetButton(ButtonConfig(title, colour, filled), primaryAction: null);

    private static UIButtonConfiguration ButtonConfig(string title, UIColor colour, bool filled)
    {
        var config = filled ? UIButtonConfiguration.FilledButtonConfiguration : UIButtonConfiguration.PlainButtonConfiguration;
        config.Title = title;
        if (filled) config.BaseBackgroundColor = colour;
        else config.BaseForegroundColor = colour;
        config.CornerStyle = UIButtonConfigurationCornerStyle.Large;
        return config;
    }

    public static string Info(string key) => NSBundle.MainBundle.ObjectForInfoDictionary(key)?.ToString() ?? "?";

    public static string LibraryVersion()
    {
        var assembly = typeof(SIPTransport).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "?";
        // Drop the commit hash SourceLink appends.
        int plus = version.IndexOf('+');
        return plus > 0 ? version[..plus] : version;
    }
}
