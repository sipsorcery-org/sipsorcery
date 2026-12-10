using System.Collections.Concurrent;
using System.Reflection;
using SIPSorcery.SIP;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Phase 1's one screen: an address, Call and End, how the call is going, the app's readings,
/// and its log, with Share log to send the log file (the way to see what happened on the phone
/// without a debugger).
/// </summary>
public class MainViewController : UIViewController
{
    private const string AddressKey = "address";
    private const int MaxLogChars = 150_000;

    private readonly ConcurrentQueue<string> _pending = new();
    private UITextField _address = null!;
    private UIButton _call = null!, _end = null!, _share = null!;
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
            Text = $"{Info("CFBundleShortVersionString")} ({Info("CFBundleVersion")}) · SIPSorcery {LibraryVersion()}",
            Font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Caption1)!,
            TextColor = UIColor.SecondaryLabel,
            AdjustsFontForContentSizeCategory = true,
        };
        _share = Button("Share log", UIColor.SystemBlue, filled: false);
        _share.TouchUpInside += (_, _) => ShareLog();
        var titles = new UIStackView([title, version]) { Axis = UILayoutConstraintAxis.Vertical, Spacing = 2 };
        var header = new UIStackView([titles, _share]) { Axis = UILayoutConstraintAxis.Horizontal, Alignment = UIStackViewAlignment.Center, Distribution = UIStackViewDistribution.EqualSpacing };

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
        _log = new UITextView
        {
            Editable = false,
            Font = logFont,
            BackgroundColor = UIColor.SecondarySystemBackground,
            TextContainerInset = new UIEdgeInsets(6, 4, 6, 4),
        };
        _log.Layer.CornerRadius = 8;

        var stack = new UIStackView([header, _address, buttons, _status, _readings, _log])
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
        _call.Enabled = !inCall;
        _end.Enabled = inCall;
        _address.Enabled = !inCall;
        _status.Text = call == null ? "Ready" : call.State switch
        {
            CallState.Calling => $"Calling {call.Destination}…",
            CallState.Ringing => "Ringing…",
            CallState.Connected => $"Connected {Duration(call)} · {call.Format?.FormatName} · {(call.Srtp ? "SRTP" : "not encrypted")}",
            _ => $"Ended: {call.EndReason}",
        };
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
        bool atBottom = _log.ContentOffset.Y >= _log.ContentSize.Height - _log.Bounds.Height - 60;
        var storage = _log.TextStorage;
        storage.BeginEditing();
        storage.Append(new NSAttributedString(text, _logAttributes));
        if (storage.Length > MaxLogChars) storage.DeleteRange(new NSRange(0, storage.Length - MaxLogChars * 2 / 3));
        storage.EndEditing();
        if (atBottom) _log.ScrollRangeToVisible(new NSRange(storage.Length, 0));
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

    private static UIButton Button(string title, UIColor colour, bool filled)
    {
        var config = filled ? UIButtonConfiguration.FilledButtonConfiguration : UIButtonConfiguration.PlainButtonConfiguration;
        config.Title = title;
        if (filled) config.BaseBackgroundColor = colour;
        else config.BaseForegroundColor = colour;
        config.CornerStyle = UIButtonConfigurationCornerStyle.Large;
        return UIButton.GetButton(config, primaryAction: null);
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
