using System.Text.Json.Nodes;
using AVFoundation;
using CoreFoundation;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The shared host (<see cref="PageHost"/>, the page ↔ <see cref="Phone"/> bridge) on the iPhone:
/// the page in a WKWebView (<see cref="PageViewController"/>), the log in <see cref="AppLog"/>,
/// and the calls' media native (<see cref="NativeMediaFactory"/>), under CallKit
/// (<see cref="CallCenter"/>). One for the app's life: the phone stays registered while the page
/// comes and goes.
/// </summary>
public sealed class IosHost : PageHost
{
    private const int LevelsMs = 80;   // the level bars, a dozen times a second

    private PageViewController? _page;
    private bool _readyBefore;
    private volatile bool _foreground = true;
    private volatile LevelSource? _levels;
    private readonly Timer _levelsTimer;

    private sealed record LevelSource(string Id, CallAudio Audio);

    public CallCenter Calls { get; }

    // canRelay: Settings › Network's Cloudflare relay, as on the desktop. On mobile data UDP from
    // the phone to the far end's relay can fail to get through, where TCP to the phone's own relay doesn't.
    // dualStack: SIP on IPv6 as well as IPv4, for IPv6-only networks (Nat64.cs).
    public IosHost(Settings settings) : base(settings, plugins: null, media: new NativeMediaFactory(), canRelay: true, dualStack: true)
    {
        Calls = new CallCenter(Phone);
        Calls.MuteChanged += (id, muted) => Post(new { type = "native-muted", id, muted });
        Calls.FocusChanged += OnFocusChanged;
        Calls.FocusChanged += PostRoute;
        Calls.RouteChanged += PostRoute;
        // A push: SIP opens and registers, so the server can send the call, under a background
        // task so the app keeps running while it waits for the INVITE (even for a call the user's
        // declined, whose INVITE gets busy); SIP closes again once that's over.
        Calls.PushArrived += () =>
        {
            if (_pushTask == UIApplication.BackgroundTaskInvalid)
                _pushTask = UIApplication.SharedApplication.BeginBackgroundTask("push call", EndPushTask);
            Phone.Wake("a call by push");
        };
        Calls.PushWaitOver += () =>
        {
            if (!Calls.WaitingForPush) EndPushTask();
            SuspendWhenIdle();
        };
        _levelsTimer = new Timer(_ => SendLevels(), null, Timeout.Infinite, Timeout.Infinite);
        // The bars only while they can be seen.
        UIApplication.Notifications.ObserveDidBecomeActive((_, _) =>
        {
            _foreground = true;
            OnFocusChanged();
            // The relay's passwords are renewed on a timer, which doesn't run while the app's suspended.
            Network.Refresh("the app came forward");
        });
        UIApplication.Notifications.ObserveWillResignActive((_, _) => { _foreground = false; OnFocusChanged(); });
        // A call that ends in the background (hung up from the lock screen) lets SIP close.
        Phone.Changed += () => DispatchQueue.MainQueue.DispatchAsync(SuspendWhenIdle);
        // A change of network (Wi-Fi to mobile data, say): the registrations and calls move to it.
        // The runtime doesn't report one on iOS; the Network framework's path monitor does.
        Nat64Network.PathChanged += Phone.NetworkChanged;
    }

    // ---- Suspension ----

    private bool _inBackground;
    private nint _suspendTask = UIApplication.BackgroundTaskInvalid;

    /// <summary>
    /// From the scene: the app's gone to the background. SIP closes before the app's suspended
    /// (<see cref="Phone.SuspendChannels"/>), or, with a call going, once the last call ends.
    /// </summary>
    public void EnteredBackground()
    {
        _inBackground = true;
        SuspendWhenIdle();
    }

    /// <summary>
    /// iOS launched the app in the background (for a push): no scene comes, so nothing says it's in
    /// the background but this. SIP closes once the push's call is over.
    /// </summary>
    public void LaunchedInBackground() => _inBackground = true;

    /// <summary>From the scene: the app's coming back, so SIP listens again.</summary>
    public void ComingBack()
    {
        _inBackground = false;
        Phone.ResumeChannels();
    }

    /// <summary>
    /// In the background with no call (nor a push waiting for one): closes SIP a second later, which lets a call's last
    /// messages go (the 200 OK to a BYE), under a background task so it's done before the app's
    /// suspended. Coming back in that second leaves it open.
    /// </summary>
    private void SuspendWhenIdle()
    {
        if (!_inBackground || Phone.ChannelsSuspended || _suspendTask != UIApplication.BackgroundTaskInvalid || !Phone.Idle || Calls.WaitingForPush) return;
        _suspendTask = UIApplication.SharedApplication.BeginBackgroundTask("close SIP", EndSuspendTask);
        NSTimer.CreateScheduledTimer(1, _ =>
        {
            // A push that came in that second waits for its INVITE.
            if (_inBackground && !Calls.WaitingForPush) Phone.SuspendChannels();
            EndSuspendTask();
        });
    }

    private nint _pushTask = UIApplication.BackgroundTaskInvalid;

    private void EndPushTask()
    {
        if (_pushTask == UIApplication.BackgroundTaskInvalid) return;
        UIApplication.SharedApplication.EndBackgroundTask(_pushTask);
        _pushTask = UIApplication.BackgroundTaskInvalid;
    }

    private void EndSuspendTask()
    {
        if (_suspendTask == UIApplication.BackgroundTaskInvalid) return;
        UIApplication.SharedApplication.EndBackgroundTask(_suspendTask);
        _suspendTask = UIApplication.BackgroundTaskInvalid;
    }

    // ---- The level bars ----

    private void OnFocusChanged()
    {
        if (_levels is { } old) old.Audio.Sent.On = old.Audio.Heard.On = false;
        var audio = Calls.Focus?.CallAudio;
        _levels = audio != null && Calls.FocusId is { } id && _foreground ? new LevelSource(id, audio) : null;
        if (_levels is { } now) now.Audio.Sent.On = now.Audio.Heard.On = true;
        _levelsTimer.Change(_levels != null ? LevelsMs : Timeout.Infinite, LevelsMs);
    }

    private void SendLevels()
    {
        if (_levels is not { } source || !PageReady) return;
        var audio = source.Audio;
        if (!audio.Live) return;
        try
        {
            Post(new { type = "native-levels", id = source.Id, them = audio.Heard.Bars(audio.CodecRate), me = audio.Sent.Bars(audio.CodecRate), rx = audio.Received.Packets });
        }
        catch (Exception ex)
        {
            AppLog.Detail($"levels: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The page's view, once it's made; messages go to it from then on.</summary>
    public void Attach(PageViewController page) => _page = page;

    protected override void SendToPage(string json)
    {
        // Before the page has said it's ready there's nothing to take them: what it needs then
        // (the state, history, a call's media) is sent again when it is.
        if (!PageReady) return;
        DispatchQueue.MainQueue.DispatchAsync(() => _page?.Deliver(json));
    }

    protected override void LogLine(string text)
    {
        // The shared host's lines come stamped, as the desktop's log file has them, and AppLog
        // stamps its own. Unstamped ones are whole SIP messages: those go to the file only.
        if (text.Length > 13 && text[2] == ':' && text[5] == ':' && text[8] == '.' && text[12] == ' ') AppLog.Write(text[13..]);
        else AppLog.Detail(text);
    }

    protected override void OnMainThread(Action action) => DispatchQueue.MainQueue.DispatchAsync(action);

    // The page loaded again (iOS ended the web view's process): it has the calls from the state,
    // but not that their media is the app's.
    protected override void OnPageReady()
    {
        if (_readyBefore)
        {
            foreach (var c in Phone.Calls)
                if (c.State == Phone.CallState.Connected && c.Media is NativeCallMedia media) Post(new { type = "media-native", id = c.Id, video = media.Video.HasValue });
        }
        _readyBefore = true;
        _routeSent = null;
        PostRoute();
    }

    // ---- The audio route ----

    private string? _routeSent;

    /// <summary>Where the call's audio goes, for the page's ▾ by Mute, when it changes. On the main thread.</summary>
    private void PostRoute()
    {
        if (!PageReady) return;
        var (name, kind) = AudioRoutes.Current();
        if (_routeSent == $"{kind}\n{name}") return;
        _routeSent = $"{kind}\n{name}";
        Post(new { type = "native-route", name, kind });
    }

    /// <summary>
    /// A message from the web view. Most go straight to the shared host. A call placed or answered
    /// asks for the microphone first (and the camera, with video), as iOS wants it asked when it's
    /// needed; answering and ending go through CallKit (<see cref="CallCenter"/>), which does them.
    /// </summary>
    public async Task FromPage(string json)
    {
        JsonObject? msg;
        try { msg = JsonNode.Parse(json)?.AsObject(); }
        catch { msg = null; }
        var type = (string?)msg?["type"];
        var id = (string?)msg?["id"] ?? "";
        switch (type)
        {
            case "dial":
            {
                bool video = (bool?)msg!["video"] ?? false;
                await AskForMicrophone();
                if (video) await AskForCamera();
                Calls.Dialling(video);
                break;
            }
            case "answer":
                await AskForMicrophone();
                if ((bool?)msg!["video"] == true) await AskForCamera();
                await Calls.Answer(id, () => OnPageMessage(json));
                return;
            case "hangup" or "decline":
                await Calls.End(id, () => OnPageMessage(json));
                return;
        }
        await OnPageMessage(json);
    }

    protected override Task OnHostMessageAsync(string type, JsonObject msg)
    {
        switch (type)
        {
            case "copy":
                UIPasteboard.General.String = (string?)msg["text"] ?? "";
                WriteLog((bool?)msg["secret"] == true ? "copied (a secret: not logged)" : "copied");
                break;
            case "open-url":
                // Go live's watch link: Broadcast Box's only, as on the desktop.
                if ((string?)msg["url"] is { } open && open.StartsWith("https://b.siobud.com/", StringComparison.OrdinalIgnoreCase)
                    && NSUrl.FromString(open) is { } url)
                {
                    UIApplication.SharedApplication.OpenUrl(url, new UIApplicationOpenUrlOptions(), null);
                    WriteLog($"opened {open}");
                }
                break;
            case "save-png":
                // A picture the page drew (the SIP ladder): the share sheet, to save or send it.
                _page?.ShareFile((string?)msg["name"] ?? "picture.png", Convert.FromBase64String((string?)msg["data"] ?? ""));
                break;
            case "share-log":
                _page?.ShareLog();
                break;
            case "bench":
                RunBench();
                break;
            case "native-media":
                Calls.SetPageMedia((string?)msg["id"] ?? "", (bool?)msg["muted"] ?? false, (bool?)msg["camOn"] ?? true);
                break;
            case "native-self":
                Calls.SetSelfView((bool?)msg["on"] ?? true);
                break;
            case "native-layout":
                DispatchQueue.MainQueue.DispatchAsync(() => _page?.Layout(msg));
                break;
            case "audio-route":
                _page?.ShowRoutes(AudioRoutes.Available(Calls.SetSpeaker));
                break;
            default:
                AppLog.Detail($"page: {type} isn't for the iPhone");
                break;
        }
        return Task.CompletedTask;
    }

    private static Task AskForMicrophone()
    {
        if (AVAudioApplication.SharedInstance.RecordPermission != AVAudioApplicationRecordPermission.Undetermined) return Task.CompletedTask;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AppLog.Write("mic: asking for the microphone");
        AVAudioApplication.RequestRecordPermission(granted =>
        {
            AppLog.Write(granted ? "mic: allowed" : "mic: not allowed, so the far end will hear the test tone");
            DispatchQueue.MainQueue.DispatchAsync(() => asked.TrySetResult());
        });
        return asked.Task;
    }

    private static Task AskForCamera()
    {
        if (AVCaptureDevice.GetAuthorizationStatus(AVAuthorizationMediaType.Video) != AVAuthorizationStatus.NotDetermined) return Task.CompletedTask;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AppLog.Write("camera: asking for the camera");
        AVCaptureDevice.RequestAccessForMediaType(AVAuthorizationMediaType.Video, granted =>
        {
            AppLog.Write(granted ? "camera: allowed" : "camera: not allowed, so they'll see nothing of ours");
            DispatchQueue.MainQueue.DispatchAsync(() => asked.TrySetResult());
        });
        return asked.Task;
    }

    private bool _benchRunning;

    // Times each piece of the call's audio work on its own (Bench.cs), off the main thread; a
    // few seconds. Not during a call, which it would compete with.
    private void RunBench()
    {
        if (Phone.Calls.Any(c => c.Live))
        {
            WriteLog("bench: end the call first");
            return;
        }
        if (_benchRunning) return;
        _benchRunning = true;
        WriteLog("bench: running (a few seconds)…");
        Task.Run(() =>
        {
            try
            {
                foreach (var line in Bench.Run(LocalNetwork.Target()?.Target)) WriteLog(line);
                if (RuntimeCheck.Flush() is { } runtime) WriteLog(runtime);
            }
            catch (Exception ex)
            {
                WriteLog($"bench: failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                _benchRunning = false;
            }
        });
    }
}
