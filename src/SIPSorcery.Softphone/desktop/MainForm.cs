using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SIPSorcery.Softphone;

/// <summary>
/// The window: a WebView2 showing <c>wwwroot/index.html</c>, with the shared host
/// (<see cref="PageHost"/>, the page ↔ <see cref="Phone"/> bridge) behind it. What's the desktop's
/// own: the window and the notification area icon, the log file, network input
/// (<see cref="NetInput"/>), plugins, and the page messages only a PC answers: copy (the
/// clipboard), save-png (a Save dialog), open-url (your browser), and network input's net-*.
/// </summary>
internal sealed class MainForm : Form
{
    private readonly Settings _settings;
    private readonly Host _host;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };

    /// <summary>
    /// The smallest the page gets, in CSS pixels: the narrowest phone the web softphone's layout is
    /// made for. The page reacts to the window's size as the web softphone does to the browser's,
    /// down to its phone layout at 500 px and under (styles.css), so this is the only limit.
    /// </summary>
    private static readonly Size MinPageSize = new(360, 560);

    /// <summary>
    /// The window's minimum size: <see cref="MinPageSize"/> at the monitor's scaling, plus the frame.
    /// Window sizes are device pixels, so a fixed one would let the page get narrower on a scaled
    /// display than on an unscaled one. Again whenever the window moves to a monitor with other scaling.
    /// </summary>
    private void ApplyMinimumSize()
    {
        float scale = DeviceDpi / 96f;
        MinimumSize = SizeFromClientSize(new Size((int)Math.Ceiling(MinPageSize.Width * scale), (int)Math.Ceiling(MinPageSize.Height * scale)));
    }
    private readonly NetInput _netInput;
    private readonly StreamWriter _logFile;
    private bool _logClosed;   // under lock (_logFile): set as the window closes, as the file is disposed
    private readonly TrayIcon _tray;
    private bool _quitting;   // Quit was chosen: closing the window now ends the app, rather than hiding it
    private bool _askingToQuit;   // Quit's "calls in progress" question is open
    private string? _lastSaveDir;   // where the last picture went: the next one's asked there first

    /// <summary>The shared host, with the window's part: its web view, thread, log file and own messages.</summary>
    private sealed class Host : PageHost
    {
        private readonly MainForm _form;

        public Host(MainForm form, Settings settings, PluginHost plugins) : base(settings, plugins, canRelay: true) => _form = form;

        // The library's log, and the phone's events, can come on their own threads as soon as the
        // base constructor has hooked them up, a moment before _form is set here: dropped till then.
        protected override void SendToPage(string json) => _form?.Post(json);

        protected override void LogLine(string text) => _form?.LogLine(text);

        protected override void OnMainThread(Action action) => _form.BeginInvoke(action);

        // A call coming in while the window's closed to the notification area, or minimised: the
        // window comes back, since that's where it's answered.
        protected override void IncomingCallRinging(Phone.Call call) => _form.BeginInvoke(_form.RevealForCall);

        protected override Task OnHostMessageAsync(string type, JsonObject msg) { _form.OnHostMessage(type, msg); return Task.CompletedTask; }

        protected override void OnPageReady()
        {
            var net = _form._netInput;
            if (net.LoadNote != null) WriteLog(net.LoadNote);
            // Network input listens once there's a page to answer its publishers.
            net.Start();
            if (net.On) WriteLog(net.Address != null ? $"network input: publish to {net.Address}" : $"network input not listening: {net.Error}");
        }

        // Network input (NetInput.cs): on, where publishers post and with what key, why it isn't
        // listening, and the publisher sending now (its session) if there is one.
        protected override object? NetInputState()
        {
            var n = _form._netInput;
            return new { on = n.On, address = n.Address, token = n.Token, error = n.Error, session = n.Session, from = n.From };
        }
    }

    public MainForm(Settings settings)
    {
        _settings = settings;
        _logFile = new StreamWriter(Path.Combine(AppData.Directory, $"softphone-{settings.Profile}.log"), append: false) { AutoFlush = true };
        _netInput = new NetInput(settings.Profile, settings.WhipInputPort, settings.WhipToken);
        // Plugins (PluginHost.cs): programs on this PC that answer calls for you. Off until
        // turned on in Settings; the pipe opens once the page is there.
        _host = new Host(this, settings, new PluginHost(settings.Profile, settings.PluginRingSeconds));
        _netInput.Log += _host.WriteLog;
        _netInput.Offer += (session, sdp) => _host.Post(new { type = "net-offer", session, sdp });
        _netInput.Ended += session => _host.Post(new { type = "net-ended", session });
        _netInput.Changed += _host.PostState;
        Text = "SIPSorcery Softphone";
        // softphone.ico, embedded: every size, so the title bar gets the 16 px drawing, not a shrunken 32.
        using (var ico = typeof(MainForm).Assembly.GetManifestResourceStream("SIPSorcery.Softphone.softphone.ico"))
        {
            if (ico != null) Icon = new Icon(ico);
        }
        // The profile's name too, when there's more than one softphone's icon to tell apart.
        _tray = new TrayIcon(Icon ?? SystemIcons.Application, settings.Profile == "default" ? Text : $"{Text} ({settings.Profile})");
        _tray.Open += Reveal;
        _tray.Quit += Quit;
        ClientSize = new Size(1100, 720);
        ApplyMinimumSize();
        DpiChanged += (_, _) => ApplyMinimumSize();
        WindowPlacement.Restore(this, settings.Profile);   // where and how big it was when last closed
        Controls.Add(_web);

        Load += async (_, _) => await StartAsync();
        // Once there's a window to bring forward. A launch before then waits for the pipe.
        Shown += (_, _) => SingleInstance.Listen(_settings.Profile, args => BeginInvoke(() => LaunchedAgain(args)), _host.WriteLog);
        FormClosing += (_, e) =>
        {
            // The × (or Alt+F4) only hides the window, as a softphone's does: it stays registered
            // and listening, in the notification area. Quit, on the icon's menu, ends it, and so
            // does Windows shutting down or signing out, Task Manager, or another program closing
            // it (taskkill without /f, whose WM_CLOSE comes with no reason).
            if (e.CloseReason == CloseReason.UserClosing && !_quitting)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            _tray.Dispose();
            WindowPlacement.Save(this, _settings.Profile);
            _netInput.Dispose();
            _host.Dispose();
            // The library goes on logging from its own threads after this (TCP and TLS connections
            // dropping as the process ends), so the host stops listening first and the file is
            // closed under its lock; a write after that is dropped rather than throwing on one of
            // those threads, which took the process down with the error box's sound and no box to see.
            lock (_logFile) { _logClosed = true; _logFile.Dispose(); }
        };
    }

    private async Task StartAsync()
    {
        var args = "--disable-features=WebRtcHideLocalIpsWithMdns --autoplay-policy=no-user-gesture-required";
        if (_settings.FakeMedia) args += " --use-fake-device-for-media-stream=fps=30 --use-fake-ui-for-media-stream";
        var dataDir = Path.Combine(AppData.Directory, "WebView2", _settings.Profile);
        var env = await CoreWebView2Environment.CreateAsync(null, dataDir, new CoreWebView2EnvironmentOptions(args));
        await _web.EnsureCoreWebView2Async(env);

        var core = _web.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping("softphone.app", Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            CoreWebView2HostResourceAccessKind.Deny);
        // The page is ours, so camera and microphone are always allowed; there's no browser prompt in an app.
        core.PermissionRequested += (_, e) =>
        {
            if (e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone)
                e.State = CoreWebView2PermissionState.Allow;
        };
        core.WebMessageReceived += async (_, e) => await _host.OnPageMessage(e.WebMessageAsJson);
        core.Settings.AreDevToolsEnabled = true;
        // The version, for the foot of Settings: the app's (the .csproj's), the SIPSorcery library's, and the commit this was built from.
        await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.softphoneVersion = {JsonSerializer.Serialize(PageHost.VersionInfo(typeof(MainForm).Assembly))};");
        var query = new List<string>();
        if (_settings.CameraOff) query.Add("camera=off");
        if (_settings.Diagnostics) query.Add("diag=1");
        if (_settings.VideoCall) query.Add("call=video");
        if (_settings.TestPattern) query.Add("video=test");
        if (_settings.AudioBars) query.Add("video=bars");
        if (_settings.AddVideoAfter is { } after) query.Add($"addvideo={after}");
        if (!string.IsNullOrEmpty(_settings.Say)) query.Add("say=" + Uri.EscapeDataString(_settings.Say));
        if (!string.IsNullOrEmpty(_settings.Dtmf)) query.Add("dtmf=" + Uri.EscapeDataString(_settings.Dtmf));
        if (!string.IsNullOrEmpty(_settings.GoLive)) query.Add("golive=" + Uri.EscapeDataString(_settings.GoLive));
        if (!string.IsNullOrEmpty(_settings.LiveToken)) query.Add("livetoken=" + Uri.EscapeDataString(_settings.LiveToken));
        core.Navigate("https://softphone.app/index.html" + (query.Count > 0 ? "?" + string.Join("&", query) : ""));

        _host.Start();
    }

    /// <summary>The page's messages that only the desktop answers. On the UI thread, as the page's messages come.</summary>
    private void OnHostMessage(string type, JsonObject msg)
    {
        switch (type)
        {
            case "save-png":
            {
                // A picture the page drew (the SIP ladder): where to put it is asked here, the
                // page can't save a file.
                using var dlg = new SaveFileDialog
                {
                    Title = (string?)msg["title"] ?? "Save the picture",
                    Filter = "PNG image (*.png)|*.png",
                    FileName = (string?)msg["name"] ?? "picture.png",
                    DefaultExt = "png",
                    AddExtension = true,
                    InitialDirectory = _lastSaveDir ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                };
                if (dlg.ShowDialog(this) != DialogResult.OK) break;
                try
                {
                    File.WriteAllBytes(dlg.FileName, Convert.FromBase64String((string)msg["data"]!));
                    _lastSaveDir = Path.GetDirectoryName(dlg.FileName);
                    _host.WriteLog($"saved {dlg.FileName}");
                }
                catch (Exception ex) { _host.WriteLog($"couldn't save {dlg.FileName}: {ex.Message}"); }
                break;
            }
            case "open-url":
                // Go live's watch link, in your browser: Broadcast Box's only, nothing else.
                if ((string?)msg["url"] is { } open && open.StartsWith("https://b.siobud.com/", StringComparison.OrdinalIgnoreCase)
                    && Uri.TryCreate(open, UriKind.Absolute, out _))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(open) { UseShellExecute = true });
                    _host.WriteLog($"opened {open}");
                }
                break;
            case "copy":
                // The host's clipboard rather than the page's, which needs permissions the
                // page may not have.
                Clipboard.SetText((string)msg["text"]!);
                // An address says what it was; the debug log or an SDP, how much.
                var copied = (string)msg["text"]!;
                // A secret (network input's stream key, or a command line with it in): not logged.
                if ((bool?)msg["secret"] == true) { _host.WriteLog("copied (a stream key: not logged)"); break; }
                _host.WriteLog(copied.Contains('\n') || copied.Length > 200 ? $"copied {copied.Split('\n').Length} lines" : $"copied {copied}");
                break;
            case "net-input":
                _netInput.SetOn((bool?)msg["on"] ?? false);
                break;
            case "net-new-key":
                _netInput.NewKey();
                break;
            case "net-answer":
                _netInput.Answer((string?)msg["session"] ?? "", (string)msg["sdp"]!);
                break;
            case "net-refused":
                _host.WriteLog($"network input: the page couldn't take the stream: {(string?)msg["text"]}");
                _netInput.Closed((string?)msg["session"] ?? "");
                break;
            case "net-closed":
                _netInput.Closed((string?)msg["session"] ?? "");
                break;
        }
    }

    /// <summary>
    /// The app was launched again with this profile (see <see cref="SingleInstance"/>): come
    /// forward, and if that launch had <c>--dial</c>, place its call, a video call with
    /// <c>--video</c>. Its other switches are for starting a copy and are ignored here.
    /// </summary>
    private void LaunchedAgain(string[] args)
    {
        Reveal();
        int at = Array.IndexOf(args, "--dial");
        if (at < 0 || at + 1 >= args.Length || string.IsNullOrWhiteSpace(args[at + 1])) return;
        _host.DialFromLaunch(args[at + 1], args.Contains("--video"));
    }

    /// <summary>Shows the window, from the notification area or minimised, and brings it to the front.</summary>
    private void Reveal()
    {
        if (!Visible) Show();
        SingleInstance.BringForward(this);
    }

    /// <summary>
    /// A call is ringing: the window comes back if it's closed to the notification area or
    /// minimised. Windows only lets it take the foreground if you aren't busy in another app;
    /// if you are, its taskbar button flashes instead.
    /// </summary>
    private void RevealForCall()
    {
        if (!Visible || WindowState == FormWindowState.Minimized) Reveal();
    }

    /// <summary>The window's ×: it goes, and the softphone carries on in the notification area.</summary>
    private void HideToTray()
    {
        Hide();
        LogLine($"{DateTime.Now:HH:mm:ss.fff} window closed: still running in the notification area");
        // Once, ever: the first time, say where it's gone and how to quit, which isn't the × now.
        var shown = Path.Combine(AppData.Directory, "tray-hint-shown");
        if (File.Exists(shown)) return;
        _tray.Notify("Softphone is still running",
            "It's in the notification area, ready for calls. To quit, right-click its icon (under ^ if it's hidden) and choose Quit.");
        try { File.WriteAllText(shown, ""); } catch { /* shown again next time: no harm */ }
    }

    /// <summary>Quit, on the notification area icon's menu: ends the app, after asking if it would end calls.</summary>
    private void Quit()
    {
        // Quit again while it's asking: the question's still open, so not a second one.
        if (_askingToQuit) return;
        int live = _host.Phone.Calls.Count(c => c.Live);
        if (live > 0)
        {
            Reveal();
            var question = live == 1 ? "Quitting ends the call in progress." : $"Quitting ends the {live} calls in progress.";
            _askingToQuit = true;
            DialogResult answer;
            try
            {
                answer = MessageBox.Show(this, $"{question} Quit anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
            }
            finally { _askingToQuit = false; }
            if (answer != DialogResult.Yes) return;
        }
        _quitting = true;
        Close();
    }

    /// <summary>A line to the log file, from any thread; dropped once the window has closed it.</summary>
    private void LogLine(string text)
    {
        lock (_logFile) if (!_logClosed) _logFile.WriteLine(text);
    }

    /// <summary>A message (JSON) to the page, from any thread: on the UI thread, while there's a window.</summary>
    private void Post(string json)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            // The window can go between the check and here, as it closes: then there's no one to tell.
            try { BeginInvoke(() => Post(json)); } catch (InvalidOperationException) { }
            return;
        }
        _web.CoreWebView2?.PostWebMessageAsJson(json);
    }
}
