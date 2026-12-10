using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreGraphics;
using WebKit;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Phase 2a (PLAN.md section 7): a call's video through the desktop's relay (<see cref="MediaRelay"/>,
/// video only) to a cut-down page in a WKWebView, which captures the camera, encodes and decodes
/// H.264 (WebKit, in hardware) and shows both pictures. The questions: does the page's camera
/// and decoding keep going while CallKit holds the audio session, and does the link between the
/// app and its own web view form at all (WebKit ignores loopback).
/// </summary>
/// <remarks>
/// <para>The page, <c>VideoPage.html</c>, is served from the app as <c>app://localhost/</c>, which
/// WebKit counts as a secure origin for the camera. It talks to the app through a script message
/// handler (<c>host</c>, JSON strings) and the app to it through <c>onHost(…)</c>.</para>
/// <para>The app's end of the link is an <see cref="IPageLink"/>: the relay in a call, or
/// <see cref="EchoLink"/> for the link test, which needs no call.</para>
/// <para>The app's peer connection offers, the page answers. The page opens the camera before
/// answering: until it has it, WebKit offers mDNS names for its candidates, which SIPSorcery can't
/// resolve on iOS (multicast needs an entitlement), so those are taken out of the answer and the
/// page found by its checks instead (a peer-reflexive candidate). Everything about the link, the
/// camera and the frames goes to the log.</para>
/// </remarks>
public sealed class PageVideo : NSObject, IVideoPath, IWKScriptMessageHandler, IWKUrlSchemeHandler
{
    private const string Scheme = "app";
    private const string PageUrl = "app://localhost/video.html";

    private readonly Func<IPageLink> _makeLink;
    private readonly FrameTimes _frames;
    private readonly WKWebView _web;
    // WebKit holds its UI delegate weakly.
    private readonly CaptureGrant _grant = new();
    private IPageLink? _link;
    private bool _cameraOn = true, _disposed, _offered;
    private Stats? _last, _logged;
    private string _lastLine = "no report from the page yet";

    public UIView View => _web;

    /// <param name="makeLink">The app's end of the link, made once the page has loaded.</param>
    /// <param name="frames">Where the frames the page shows are noted.</param>
    public PageVideo(Func<IPageLink> makeLink, FrameTimes frames)
    {
        _makeLink = makeLink;
        _frames = frames;
        var config = new WKWebViewConfiguration
        {
            AllowsInlineMediaPlayback = true,
            MediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypes.None,
            AllowsPictureInPictureMediaPlayback = false,
        };
        config.SetUrlSchemeHandler(this, Scheme);
        config.UserContentController.AddScriptMessageHandler(this, "host");
        _web = new WKWebView(CGRect.Empty, config)
        {
            UIDelegate = _grant,
            Opaque = false,
            BackgroundColor = UIColor.Black,
        };
        _web.ScrollView.ScrollEnabled = false;
        _web.ScrollView.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Never;
        if (OperatingSystem.IsIOSVersionAtLeast(16, 4)) _web.Inspectable = true;
    }

    public bool CameraOn
    {
        get => _cameraOn;
        set
        {
            _cameraOn = value;
            if (_offered) Send(w => { w.WriteString("t", "camera"); w.WriteBoolean("on", value); });
        }
    }

    public void Start()
    {
        AppLog.Write($"page: loading {PageUrl}");
        _web.LoadRequest(new NSUrlRequest(new NSUrl(PageUrl)));
    }

    // The page is loaded and says so: make the link and offer it.
    private async Task OfferAsync()
    {
        if (_link != null || _disposed) return;
        string name = "link";
        try
        {
            var link = _makeLink();
            _link = link;
            name = link.Name;
            var offer = await link.CreateOfferAsync();
            if (_disposed) return;
            AppLog.Write($"{name}: our candidates for the page: {Candidates(offer)}");
            AppLog.Detail($"{name}: offer to the page\n{offer.TrimEnd()}");
            _offered = true;
            Send(w =>
            {
                w.WriteString("t", "offer");
                w.WriteString("sdp", offer);
                w.WriteBoolean("camera", _cameraOn);
            });
        }
        catch (Exception ex)
        {
            AppLog.Write($"{name}: couldn't make the offer: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void OnAnswer(string sdp)
    {
        if (_link is not { } link) return;
        AppLog.Detail($"{link.Name}: the page's answer\n{sdp.TrimEnd()}");
        // mDNS names (a page without the camera) can't be resolved here: leave them out, and let
        // the page's checks find it (a peer-reflexive candidate).
        var lines = sdp.Split('\n');
        var mdns = lines.Where(l => l.StartsWith("a=candidate:") && l.Contains(".local ", StringComparison.OrdinalIgnoreCase)).ToList();
        if (mdns.Count > 0) sdp = string.Join('\n', lines.Except(mdns));
        AppLog.Write($"{link.Name}: the page's candidates: {Candidates(sdp)}" +
            (mdns.Count > 0 ? $"; {mdns.Count} mDNS {(mdns.Count == 1 ? "name" : "names")} left out (the page hasn't the camera), so it's found by its checks" : ""));
        link.SetAnswer(sdp);
    }

    // The candidates in an SDP, short: "host 192.168.1.77:51234 udp, …".
    private static string Candidates(string sdp)
    {
        var found = Regex.Matches(sdp, @"a=candidate:\S+ \d+ (\w+) \d+ (\S+) (\d+) typ (\w+)")
            .Select(m => $"{m.Groups[4].Value} {m.Groups[2].Value}:{m.Groups[3].Value} {m.Groups[1].Value.ToLowerInvariant()}")
            .Distinct().ToList();
        return found.Count == 0 ? "none" : string.Join(", ", found);
    }

    [Export("userContentController:didReceiveScriptMessage:")]
    public void DidReceiveScriptMessage(WKUserContentController userContentController, WKScriptMessage message)
    {
        if (_disposed || message.Body?.ToString() is not { } json) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            switch (m.GetProperty("t").GetString())
            {
                case "ready":
                    AppLog.Write($"page: {Str(m, "about")}");
                    _ = OfferAsync();
                    break;
                case "answer":
                    OnAnswer(Str(m, "sdp"));
                    break;
                case "log":
                    AppLog.Write($"page: {Str(m, "m")}");
                    break;
                case "stats":
                    OnStats(m);
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"page: couldn't read its message: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // Once a second from the page: its WebRTC stats, and each frame it showed (rVFC).
    private void OnStats(JsonElement m)
    {
        var s = new Stats(DateTime.UtcNow, m);
        if (m.TryGetProperty("frames", out var frames) && frames.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in frames.EnumerateArray())
            {
                // [rtpTimestamp or -1, received (ms since 1970) or -1, shown (ms since 1970)]
                double rtp = f[0].GetDouble(), received = f[1].GetDouble(), shown = f[2].GetDouble();
                uint? ts = rtp >= 0 ? (uint)(long)rtp : null;
                _frames.Shown(ts, shown);
                if (ts is { } t && received > 0) _frames.Hop(t, received);
            }
        }
        else if (Num(m, "shown") is { } count)
        {
            // No rVFC: the frames shown, without times.
            for (int i = 0; i < (int)count; i++) _frames.Shown(null, 0);
        }
        _last = s;
        _logged ??= s;
    }

    public string Describe()
    {
        if (_last is not { } now) return _lastLine;
        var was = _logged ?? now;
        _logged = now;
        double secs = Math.Max(0.001, (now.At - was.At).TotalSeconds);
        var m = now.Json;
        var parts = new List<string>();
        if (m.TryGetProperty("in", out var rx))
        {
            double decoded = Delta(now, was, "in", "framesDecoded") / secs;
            string size = $"{Num(rx, "frameWidth")}×{Num(rx, "frameHeight")}";
            double jbMs = Ratio(now, was, "in", "jitterBufferDelay", "jitterBufferEmittedCount") * 1000;
            double decodeMs = Ratio(now, was, "in", "totalDecodeTime", "framesDecoded") * 1000;
            parts.Add($"in {size} decoded {decoded:0.0} fps, jitter buffer {jbMs:0} ms, decode {decodeMs:0.0} ms, " +
                $"dropped {Num(rx, "framesDropped") ?? 0}, freezes {Num(rx, "freezeCount") ?? 0}, lost {Num(rx, "packetsLost") ?? 0}, " +
                $"keyframe requests {Num(rx, "pliCount") ?? 0}, {Str(rx, "decoderImplementation")}{(Bool(rx, "powerEfficientDecoder") == true ? " (hardware)" : "")}");
        }
        else parts.Add("nothing in");
        if (m.TryGetProperty("out", out var tx))
        {
            double encoded = Delta(now, was, "out", "framesEncoded") / secs;
            double kbps = Delta(now, was, "out", "bytesSent") * 8 / secs / 1000;
            double encodeMs = Ratio(now, was, "out", "totalEncodeTime", "framesEncoded") * 1000;
            parts.Add($"out {Num(tx, "frameWidth")}×{Num(tx, "frameHeight")} encoded {encoded:0.0} fps, {kbps:0} kbit/s, encode {encodeMs:0.0} ms, " +
                $"limited by {Str(tx, "qualityLimitationReason")}, {Str(tx, "encoderImplementation")}{(Bool(tx, "powerEfficientEncoder") == true ? " (hardware)" : "")}");
        }
        else parts.Add("nothing out");
        if (m.TryGetProperty("cam", out var cam) && cam.ValueKind == JsonValueKind.Object)
            parts.Add($"camera {Str(cam, "state")}{(Bool(cam, "muted") == true ? ", muted" : "")}");
        parts.Add($"WebKit's camera {_web.CameraCaptureState.ToString().ToLowerInvariant()}");
        parts.Add($"page {Str(m, "vis")}{(Bool(m, "paused") == true ? ", their video paused" : "")}");
        if (m.TryGetProperty("pair", out var pair) && pair.ValueKind == JsonValueKind.Object)
            parts.Add($"link {Str(pair, "local")} ↔ {Str(pair, "remote")}, round trip {(Num(pair, "rtt") ?? 0) * 1000:0.0} ms");
        if (_link?.Describe() is { Length: > 0 } app) parts.Add(app);
        return _lastLine = string.Join("; ", parts);
    }

    private static double Delta(Stats now, Stats was, string group, string field) =>
        now.Json.TryGetProperty(group, out var a) && was.Json.TryGetProperty(group, out var b) && Num(a, field) is { } x && Num(b, field) is { } y ? Math.Max(0, x - y) : 0;

    private static double Ratio(Stats now, Stats was, string group, string top, string bottom)
    {
        double d = Delta(now, was, group, bottom);
        return d > 0 ? Delta(now, was, group, top) / d : 0;
    }

    private static double? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Null => "?", _ => v.ToString() }
            : "?";

    private static bool? Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private sealed record Stats(DateTime At, JsonElement Json)
    {
        // The JsonDocument is disposed after the message, so keep a copy.
        public JsonElement Json { get; } = Json.Clone();
    }

    // A message to the page: onHost({...}).
    private void Send(Action<Utf8JsonWriter> write)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            write(w);
            w.WriteEndObject();
        }
        // void: onHost is async, and WebKit can't hand a promise back.
        var js = $"void onHost({Encoding.UTF8.GetString(buffer.ToArray())})";
        _web.EvaluateJavaScript(js, (_, error) =>
        {
            if (error != null) AppLog.Write($"page: couldn't send it a message: {error.LocalizedDescription}");
        });
    }

    // The page itself, from the app: app://localhost/video.html.
    [Export("webView:startURLSchemeTask:")]
    public void StartUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask)
    {
        var url = urlSchemeTask.Request.Url;
        var path = url.Path ?? "/";
        if (path is "/" or "/video.html")
        {
            var page = Page();
            var headers = NSDictionary.FromObjectsAndKeys(
                new object[] { "text/html; charset=utf-8", "no-store", page.Length.ToString(CultureInfo.InvariantCulture) },
                new object[] { "Content-Type", "Cache-Control", "Content-Length" });
            using var response = new NSHttpUrlResponse(url, 200, "HTTP/1.1", headers);
            urlSchemeTask.DidReceiveResponse(response);
            urlSchemeTask.DidReceiveData(NSData.FromArray(page));
        }
        else
        {
            using var response = new NSHttpUrlResponse(url, 404, "HTTP/1.1", new NSDictionary());
            urlSchemeTask.DidReceiveResponse(response);
        }
        urlSchemeTask.DidFinish();
    }

    [Export("webView:stopURLSchemeTask:")]
    public void StopUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask) { }

    private static byte[]? s_page;

    private static byte[] Page()
    {
        if (s_page != null) return s_page;
        using var stream = typeof(PageVideo).Assembly.GetManifestResourceStream("VideoPage.html")
            ?? throw new InvalidOperationException("VideoPage.html isn't in the app");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return s_page = copy.ToArray();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try { Send(w => w.WriteString("t", "stop")); } catch { }
            _link?.Dispose();
            _link = null;
            _web.Configuration.UserContentController.RemoveScriptMessageHandler("host");
            _web.StopLoading();
            _web.RemoveFromSuperview();
        }
        base.Dispose(disposing);
    }

    /// <summary>Lets the page have the camera without WebKit asking again: the app asked iOS already.</summary>
    private sealed class CaptureGrant : WKUIDelegate
    {
        public override void RequestMediaCapturePermission(WKWebView webView, WKSecurityOrigin origin, WKFrameInfo frame, WKMediaCaptureType type, Action<WKPermissionDecision> decisionHandler)
        {
            AppLog.Write($"page: wants the {type.ToString().ToLowerInvariant()}; granted");
            decisionHandler(WKPermissionDecision.Grant);
        }
    }
}
