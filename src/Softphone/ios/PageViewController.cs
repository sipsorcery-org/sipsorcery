using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreGraphics;
using WebKit;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The app's screen: the shared page (the desktop's <c>wwwroot</c>, in the app bundle) in a
/// WKWebView, as the desktop shows it in WebView2. The page is served from <c>app://softphone/</c>
/// by <see cref="BundleScheme"/>, and talks to <see cref="IosHost"/> through the
/// <c>chrome.webview</c> it expects: a shim, put in before the page's own scripts, that posts to
/// a script message handler and takes the host's messages from <see cref="Deliver"/>.
/// </summary>
/// <remarks>
/// The page's media is native here (media-native), so the web view never opens the camera or
/// microphone: they're refused if it asks. A video call's picture (<see cref="VideoCall"/>) is a
/// view under the web view, where the page says the call's video goes (native-layout: its stage,
/// or its tile in the grid); the page leaves that clear, and this view is painted the page's
/// colour, so the rest looks as it did.
/// </remarks>
public sealed class PageViewController : UIViewController
{
    private const string Scheme = "app";
    private const string Handler = "softphone";

    private readonly IosHost _host;
    private WKWebView _web = null!;
    private UIView? _video;
    private readonly Dictionary<string, (CGRect Box, nfloat Radius)> _videoBoxes = new();
    private bool _darkPage;

    public PageViewController(IosHost host) => _host = host;

    // The page's chrome.webview, as WebView2 gives it and web/host.js stands in for it: postMessage
    // to the host, and "message" events with the host's messages as data. Errors on the page go
    // to the app's log, there being no console to see them in.
    private static string Shim() => $$"""
        (() => {
          const listeners = [];
          window.chrome ??= {};
          window.chrome.webview = {
            postMessage: (msg) => window.webkit.messageHandlers.{{Handler}}.postMessage(JSON.stringify(msg)),
            addEventListener: (type, fn) => { if (type === "message") listeners.push(fn); },
            removeEventListener: (type, fn) => { const i = listeners.indexOf(fn); if (i >= 0) listeners.splice(i, 1); },
          };
          window.softphoneReceive = (data) => { for (const fn of [...listeners]) { try { fn({ data }); } catch (e) { console.error(e); } } };
          const report = (text) => window.webkit.messageHandlers.{{Handler}}.postMessage(JSON.stringify({ type: "log", text }));
          window.addEventListener("error", (e) => report(`page error: ${e.message} (${e.filename}:${e.lineno})`));
          window.addEventListener("unhandledrejection", (e) => report(`page error: ${e.reason?.stack ?? e.reason}`));
          window.softphoneVersion = { app: "{{Js(AppInfo.Version)}}", sipsorcery: "{{Js(AppInfo.LibraryVersion())}}", commit: "" };
          window.softphoneHost = { platform: "ios", media: "native" };
          document.documentElement.dataset.host = "ios";   // the page's iOS CSS
        })();
        """;

    // A string's content for between double quotes in a script.
    private static string Js(string s) => JsonEncodedText.Encode(s, JavaScriptEncoder.Default).ToString();

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.SystemBackground;

        var config = new WKWebViewConfiguration();
        config.SetUrlSchemeHandler(new BundleScheme(Path.Combine(NSBundle.MainBundle.BundlePath, "wwwroot")), Scheme);
        config.AllowsInlineMediaPlayback = true;
        config.MediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypes.None;
        var content = config.UserContentController;
        content.AddUserScript(new WKUserScript(new NSString(Shim()), WKUserScriptInjectionTime.AtDocumentStart, true));
        content.AddScriptMessageHandler(new Messages(json => _ = FromPage(json)), Handler);

        _web = new WKWebView(View.Bounds, config) { TranslatesAutoresizingMaskIntoConstraints = false };
        _web.ScrollView.Bounces = false;
        _web.ScrollView.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Never;
        // An app, not a page: no pinching or double-tapping it bigger.
        _web.ScrollView.Delegate = new NoZoom();
        _web.Opaque = false;
        _web.BackgroundColor = UIColor.Clear;
        _web.ScrollView.BackgroundColor = UIColor.Clear;
        _web.UnderPageBackgroundColor = UIColor.Clear;
        _web.NavigationDelegate = new Navigation();
        _web.UIDelegate = new Ui();
        View.AddSubview(_web);
        // The whole screen: the page keeps clear of the notch and the home indicator itself
        // (viewport-fit=cover, env(safe-area-inset-*) in its iOS CSS).
        NSLayoutConstraint.ActivateConstraints(
        [
            _web.LeadingAnchor.ConstraintEqualTo(View.LeadingAnchor),
            _web.TrailingAnchor.ConstraintEqualTo(View.TrailingAnchor),
            _web.TopAnchor.ConstraintEqualTo(View.TopAnchor),
            _web.BottomAnchor.ConstraintEqualTo(View.BottomAnchor),
        ]);

        _host.Attach(this);
        _host.Calls.VideoChanged += ShowVideo;
        _web.LoadRequest(new NSUrlRequest(new NSUrl($"{Scheme}://softphone/index.html")));
        AppLog.Write("page: loading");
    }

    private async Task FromPage(string json)
    {
        try { await _host.FromPage(json); }
        catch (Exception ex) { AppLog.Write($"page message failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>A message (JSON) from the host to the page. On the main thread.</summary>
    public void Deliver(string json)
    {
        _web.EvaluateJavaScript($"window.softphoneReceive({json})", (_, error) =>
        {
            if (error != null) AppLog.Detail($"page: a message didn't arrive: {error.LocalizedDescription}");
        });
    }

    // The call with the microphone's video (theirs, ours in a corner), under the page.
    private void ShowVideo(VideoCall? video)
    {
        _video?.RemoveFromSuperview();
        _video = null;
        if (video == null) return;
        var view = video.Path.View;
        view.TranslatesAutoresizingMaskIntoConstraints = true;
        view.ClipsToBounds = true;
        View!.InsertSubviewBelow(view, _web);
        _video = view;
        PlaceVideo();
    }

    /// <summary>Where the page draws each call's video now, and its colour (native-layout). On the main thread.</summary>
    public void Layout(JsonObject msg)
    {
        _videoBoxes.Clear();
        foreach (var c in msg["calls"]?.AsArray() ?? [])
        {
            if ((string?)c?["id"] is not { } id) continue;
            var box = new CGRect((double?)c["x"] ?? 0, (double?)c["y"] ?? 0, (double?)c["w"] ?? 0, (double?)c["h"] ?? 0);
            _videoBoxes[id] = (box, (nfloat)((double?)c["radius"] ?? 0));
        }
        if (Colour((string?)msg["bg"]) is { } colour)
        {
            View!.BackgroundColor = colour.Colour;
            if (_darkPage != colour.Dark)
            {
                _darkPage = colour.Dark;
                SetNeedsStatusBarAppearanceUpdate();
            }
        }
        PlaceVideo();
    }

    private void PlaceVideo()
    {
        if (_video == null) return;
        if (_host.Calls.FocusId is { } id && _videoBoxes.TryGetValue(id, out var at))
        {
            // The page's CSS pixels are points; it doesn't scroll, but the keyboard can push it up.
            var offset = _web.ScrollView.ContentOffset;
            _video.Frame = new CGRect(at.Box.X - offset.X, at.Box.Y - offset.Y, at.Box.Width, at.Box.Height);
            _video.Layer.CornerRadius = at.Radius;
            _video.Hidden = false;
        }
        else _video.Hidden = true;
    }

    // The page's --page colour, "#0f1513", and whether it's dark (for the status bar's text).
    private static (UIColor Colour, bool Dark)? Colour(string? css)
    {
        if (css is not { Length: 7 } || css[0] != '#' || !int.TryParse(css.AsSpan(1), NumberStyles.HexNumber, null, out int rgb)) return null;
        double r = (rgb >> 16 & 255) / 255.0, g = (rgb >> 8 & 255) / 255.0, b = (rgb & 255) / 255.0;
        return (UIColor.FromRGB((nfloat)r, (nfloat)g, (nfloat)b), 0.2126 * r + 0.7152 * g + 0.0722 * b < 0.5);
    }

    public override UIStatusBarStyle PreferredStatusBarStyle() => _darkPage ? UIStatusBarStyle.LightContent : UIStatusBarStyle.DarkContent;

    /// <summary>The app's log file, to send (the way to see what happened on the phone without a debugger).</summary>
    public void ShareLog()
    {
        try
        {
            var path = AppLog.SnapshotForSharing(Path.Combine(Path.GetTempPath(), "share"), $"{AppInfo.Info("CFBundleShortVersionString")}-{AppInfo.Info("CFBundleVersion")}");
            if (path == null)
            {
                AppLog.Write("No log file to share.");
                return;
            }
            Share(path);
        }
        catch (Exception ex)
        {
            AppLog.Write($"Couldn't share the log: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>A file the page made (a picture), to save or send.</summary>
    public void ShareFile(string name, byte[] data)
    {
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "share");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, Path.GetFileName(name));
            File.WriteAllBytes(path, data);
            Share(path);
        }
        catch (Exception ex)
        {
            AppLog.Write($"Couldn't share {name}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Where the call's audio goes: a menu of the routes, the current one ticked.</summary>
    public void ShowRoutes(List<AudioRoutes.Route> routes)
    {
        var sheet = UIAlertController.Create("Audio", null, UIAlertControllerStyle.ActionSheet);
        foreach (var route in routes)
        {
            sheet.AddAction(UIAlertAction.Create(route.Current ? $"{route.Name}  ✓" : route.Name, UIAlertActionStyle.Default, _ => route.Choose()));
        }
        sheet.AddAction(UIAlertAction.Create("Cancel", UIAlertActionStyle.Cancel, null));
        if (sheet.PopoverPresentationController is { } popover)
        {
            popover.SourceView = View!;
            popover.SourceRect = new CoreGraphics.CGRect(View!.Bounds.GetMidX(), View.Bounds.GetMaxY() - 80, 0, 0);
        }
        PresentViewController(sheet, true, null);
    }

    private void Share(string path)
    {
        var share = new UIActivityViewController([NSUrl.FromFilename(path)], null);
        if (share.PopoverPresentationController is { } popover)
        {
            popover.SourceView = View!;
            popover.SourceRect = new CoreGraphics.CGRect(View!.Bounds.GetMidX(), View.Bounds.GetMidY(), 0, 0);
        }
        PresentViewController(share, true, null);
    }

    private sealed class NoZoom : UIScrollViewDelegate
    {
        public override UIView ViewForZoomingInScrollView(UIScrollView scrollView) => null!;
    }

    /// <summary>The page's messages, as JSON text (the shim stringifies them).</summary>
    private sealed class Messages(Action<string> received) : NSObject, IWKScriptMessageHandler
    {
        [Export("userContentController:didReceiveScriptMessage:")]
        public void DidReceiveScriptMessage(WKUserContentController userContentController, WKScriptMessage message)
        {
            if (message.Body is NSString text) received(text.ToString());
        }
    }

    private sealed class Navigation : WKNavigationDelegate
    {
        public override void DidFinishNavigation(WKWebView webView, WKNavigation navigation) => AppLog.Write("page: loaded");

        public override void DidFailNavigation(WKWebView webView, WKNavigation navigation, NSError error) =>
            AppLog.Write($"page: failed to load: {error.LocalizedDescription}");

        public override void DidFailProvisionalNavigation(WKWebView webView, WKNavigation navigation, NSError error) =>
            AppLog.Write($"page: failed to load: {error.LocalizedDescription}");

        // iOS ends a web view's process when it needs the memory, more often in the background;
        // the page comes back as it was started, and says it's ready again.
        public override void ContentProcessDidTerminate(WKWebView webView)
        {
            AppLog.Write("page: the web view's process ended; loading the page again");
            webView.Reload();
        }

        // The page stays on its own scheme; a link anywhere else opens in Safari.
        public override void DecidePolicy(WKWebView webView, WKNavigationAction navigationAction, Action<WKNavigationActionPolicy> decisionHandler)
        {
            var url = navigationAction.Request.Url;
            if (url?.Scheme == Scheme || url?.Scheme == "about")
            {
                decisionHandler(WKNavigationActionPolicy.Allow);
                return;
            }
            if (url?.Scheme is "https" or "http" && navigationAction.NavigationType == WKNavigationType.LinkActivated)
                UIApplication.SharedApplication.OpenUrl(url, new UIApplicationOpenUrlOptions(), null);
            decisionHandler(WKNavigationActionPolicy.Cancel);
        }
    }

    private sealed class Ui : WKUIDelegate
    {
        // The calls' audio and video are the app's (CallKit's session); the page asking for the
        // camera or microphone would take them from it.
        public override void RequestMediaCapturePermission(WKWebView webView, WKSecurityOrigin origin, WKFrameInfo frame, WKMediaCaptureType type, Action<WKPermissionDecision> decisionHandler)
        {
            AppLog.Write($"page: asked for the {type.ToString().ToLowerInvariant()}: refused, the app's media is native");
            decisionHandler(WKPermissionDecision.Deny);
        }

        // A link with target=_blank: Safari.
        public override WKWebView? CreateWebView(WKWebView webView, WKWebViewConfiguration configuration, WKNavigationAction navigationAction, WKWindowFeatures windowFeatures)
        {
            if (navigationAction.Request.Url is { Scheme: "https" or "http" } url)
                UIApplication.SharedApplication.OpenUrl(url, new UIApplicationOpenUrlOptions(), null);
            return null;
        }
    }
}

/// <summary>
/// Serves the page's files from the app bundle at <c>app://softphone/</c>, with the right types
/// (WebKit loads module scripts only as JavaScript). Nothing outside the folder.
/// </summary>
internal sealed class BundleScheme(string root) : NSObject, IWKUrlSchemeHandler
{
    private readonly string _root = Path.GetFullPath(root) + Path.DirectorySeparatorChar;

    [Export("webView:startURLSchemeTask:")]
    public void StartUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask)
    {
        var url = urlSchemeTask.Request.Url;
        var relative = Uri.UnescapeDataString(url?.Path ?? "/").TrimStart('/');
        if (relative.Length == 0) relative = "index.html";
        var file = Path.GetFullPath(Path.Combine(_root, relative));
        int status = 200;
        NSData data;
        if (!file.StartsWith(_root, StringComparison.Ordinal) || !File.Exists(file))
        {
            AppLog.Write($"page: no {relative} in the app");
            status = 404;
            data = NSData.FromString("");
        }
        else data = NSData.FromFile(file)!;

        var headers = NSDictionary.FromObjectsAndKeys(
            new object[] { status == 200 ? TypeOf(file) : "text/plain", data.Length.ToString(), "no-cache" },
            new object[] { "Content-Type", "Content-Length", "Cache-Control" });
        urlSchemeTask.DidReceiveResponse(new NSHttpUrlResponse(url!, status, "HTTP/1.1", headers));
        urlSchemeTask.DidReceiveData(data);
        urlSchemeTask.DidFinish();
    }

    [Export("webView:stopURLSchemeTask:")]
    public void StopUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask)
    {
        // Each file is answered at once, so there's nothing still going to stop.
    }

    private static string TypeOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".ico" => "image/x-icon",
        ".wav" => "audio/wav",
        ".mp3" => "audio/mpeg",
        ".woff2" => "font/woff2",
        _ => "application/octet-stream",
    };
}
