//-----------------------------------------------------------------------------
// Filename: SdpViewServer.cs
//
// Description: Serves the SDP inspector page on a localhost port, with one
// trace for it to show: "sdp view" a trace file's, "sdp explain --open" the
// trace of what it explained. The page is plain HTML, CSS and ES modules,
// embedded in the CLI (Commands/sdp/page, and the SDP diff the softphone
// shares, src/Softphone/desktop/wwwroot/sdpdiff.js). Nothing else is served,
// and only to localhost: HttpListener turns away a request whose Host isn't
// localhost, so a page elsewhere can't read the trace by rebinding a name.
//
// For sdp lab, the trace is the lab's, as it's written, and there's more:
//   GET  /lab         the lab's state: what can be done now.
//   GET  /lab/events  the trace's lines as they're written, from ?from=N (or
//                     the Last-Event-ID a reconnecting browser sends), and
//                     the state when it changes: server-sent events.
//   POST /lab         an action, as JSON; the answer is the state after it.
// With a trace or a lab, for an SDP edited on the page (SdpWhatIf):
//   POST /negotiate   an offer and an answer; what SIPSorcery makes of them.
// For its browser mode (SdpBrowserLab):
//   GET  /peer/events what the lab sends the peer page ?page=ID: events too.
//   POST /peer        what the peer page sends the lab, as JSON.
// A POST must be JSON and come from the page: a page elsewhere can send a
// form to localhost, but not with this Origin or this content type.
// And for its WHIP mode (SdpWhipLab, RFC 9725):
//   POST /whip        a client's offer; the answer is ours.
//   DELETE /whip/ID   the end of its session.
// A WHIP client isn't a page, so it has no Origin: one from a page elsewhere
// is turned away.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 3.
// 21 Dec 2026  Aaron Clauson   The lab's state, events and actions, for step 4.
// 22 Dec 2026  Aaron Clauson   The browser's peer page and WHIP, for step 5.
// 22 Dec 2026  Aaron Clauson   What SIPSorcery makes of an edited SDP, for the four lanes.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpViewServer : IDisposable
{
    public const int DEFAULT_PORT = 8090;

    /// <summary>The trace's path on the server.</summary>
    public const string TRACE_PATH = "/trace.jsonl";

    /// <summary>The lab's state and actions.</summary>
    public const string LAB_PATH = "/lab";

    /// <summary>The lab's trace and state, as server-sent events.</summary>
    public const string LAB_EVENTS_PATH = "/lab/events";

    /// <summary>What SIPSorcery makes of two SDPs from the page.</summary>
    public const string NEGOTIATE_PATH = "/negotiate";

    /// <summary>What a browser's peer page sends the lab.</summary>
    public const string PEER_PATH = "/peer";

    /// <summary>What the lab sends a browser's peer page, as server-sent events.</summary>
    public const string PEER_EVENTS_PATH = "/peer/events";

    /// <summary>The prefix of the page's files among the CLI's embedded resources.</summary>
    private const string RESOURCE_PREFIX = "SdpPage/";

    /// <summary>The largest body the lab takes: an SDP, or a browser's report, is the most of one.</summary>
    private const int MAX_BODY_LENGTH = 256 * 1024;

    /// <summary>How often a quiet event stream gets a comment, to keep it open through anything in between.</summary>
    private static readonly TimeSpan KEEP_ALIVE = TimeSpan.FromSeconds(15);

    private static readonly Dictionary<string, string> _contentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
    };

    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly byte[]? _trace;
    private readonly SdpLabHost? _host;
    private readonly string _traceName;

    /// <param name="port">The localhost port.</param>
    /// <param name="trace">The trace's text.</param>
    /// <param name="traceName">The file name the page saves the trace as.</param>
    public SdpViewServer(int port, string trace, string traceName)
    {
        Url = $"http://localhost:{port}/";
        Origin = $"http://localhost:{port}";
        _trace = Encoding.UTF8.GetBytes(trace);
        _traceName = traceName;
    }

    /// <summary>A lab's page: its trace as it's written, its state and its actions.</summary>
    public SdpViewServer(int port, SdpLab lab, string traceName) : this(port, new SdpLabHost(lab), traceName)
    { }

    /// <summary>The page of the lab a host has now, which can change: see <see cref="SdpLabHost"/>.</summary>
    public SdpViewServer(int port, SdpLabHost host, string traceName)
    {
        Url = $"http://localhost:{port}/";
        Origin = $"http://localhost:{port}";
        _host = host;
        _traceName = traceName;
    }

    public string Url { get; }

    /// <summary>The page's origin: a POST from anywhere else is turned away.</summary>
    public string Origin { get; }

    /// <summary>
    /// Binds the port and starts serving. Throws <see cref="HttpListenerException"/> if the port can't be had.
    /// </summary>
    public void Start()
    {
        _listener.Prefixes.Add(Url);
        _listener.Start();
        _ = Task.Run(AcceptAsync);
    }

    /// <summary>
    /// Opens the page in the default browser. A machine with none (a server, a container) says so, and the URL
    /// is still there to open.
    /// </summary>
    public bool TryOpenBrowser()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });
            return true;
        }
        catch (Exception excp) when (excp is System.ComponentModel.Win32Exception || excp is InvalidOperationException)
        {
            return false;
        }
    }

    private async Task AcceptAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;

            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception excp) when (excp is HttpListenerException || excp is ObjectDisposedException || excp is InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var response = context.Response;

        try
        {
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; img-src 'self' data:";

            var method = context.Request.HttpMethod;
            var path = context.Request.Url?.AbsolutePath ?? "/";

            if (path == NEGOTIATE_PATH && method == "POST")
            {
                await TakeJsonAsync(context.Request, response, SdpWhatIf.NegotiateAsync).ConfigureAwait(false);
                return;
            }

            if (_host != null && path == LAB_PATH && method == "POST")
            {
                await TakeJsonAsync(context.Request, response, x => _host.Lab.ActAsync(x)).ConfigureAwait(false);
                return;
            }

            if (_host?.Lab is SdpBrowserLab && path == PEER_PATH && method == "POST")
            {
                await TakeJsonAsync(context.Request, response, TakePeerMessageAsync).ConfigureAwait(false);
                return;
            }

            if (_host?.Lab is SdpWhipLab whip && (path == SdpWhipLab.PATH || path.StartsWith(SdpWhipLab.PATH + "/", StringComparison.Ordinal)))
            {
                await WhipAsync(context.Request, response, whip, path).ConfigureAwait(false);
                return;
            }

            if (method != "GET" && method != "HEAD")
            {
                response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                response.Headers["Allow"] = _host != null && path == LAB_PATH ? "GET, HEAD, POST" : "GET, HEAD";
                return;
            }

            if (_host != null && path == LAB_EVENTS_PATH && method == "GET")
            {
                var lab = _host.Lab;
                await StreamAsync(context.Request, response, lab.Log, () => _host.Lab == lab, () => _host.Lab.State()).ConfigureAwait(false);
                return;
            }

            if (_host?.Lab is SdpBrowserLab browser && path == PEER_EVENTS_PATH && method == "GET")
            {
                var page = context.Request.QueryString["page"];

                if (browser.OutboxOf(page) is SdpLabLog outbox)
                {
                    await StreamAsync(context.Request, response, outbox, () => _host.Lab == browser && browser.OutboxOf(page) == outbox).ConfigureAwait(false);
                }
                else
                {
                    // Not a stream, so the page's EventSource doesn't try again.
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                }

                return;
            }

            byte[]? body;
            string contentType;

            if (_host != null && path == LAB_PATH)
            {
                body = Encoding.UTF8.GetBytes(_host.Lab.State().ToJsonString(SdpTraceFormat.JsonOptions));
                contentType = "application/json; charset=utf-8";
            }
            else if (path == TRACE_PATH)
            {
                body = _trace ?? Encoding.UTF8.GetBytes(_host!.Lab.Log.Text);
                contentType = "application/jsonl; charset=utf-8";
                response.Headers["Content-Disposition"] = $"inline; filename=\"{_traceName}\"";
            }
            else
            {
                var file = path == "/" ? "index.html" : path.TrimStart('/');
                body = ReadPageFile(file);
                contentType = _contentTypes.GetValueOrDefault(Path.GetExtension(file), "application/octet-stream");
            }

            if (body == null)
            {
                response.StatusCode = (int)HttpStatusCode.NotFound;
                return;
            }

            response.StatusCode = (int)HttpStatusCode.OK;
            response.ContentType = contentType;
            response.ContentLength64 = body.Length;

            if (method == "GET")
            {
                response.OutputStream.Write(body);
            }
        }
        catch (Exception excp) when (excp is HttpListenerException || excp is IOException || excp is ObjectDisposedException ||
            excp is OperationCanceledException)
        {
            // The browser went away mid-response, or the server is stopping.
        }
        finally
        {
            try
            {
                response.Close();
            }
            catch (Exception excp) when (excp is HttpListenerException || excp is ObjectDisposedException)
            { }
        }
    }

    /// <summary>
    /// An action or a message from one of the lab's pages, if it's from the page: JSON, from this origin.
    /// </summary>
    private async Task TakeJsonAsync(HttpListenerRequest request, HttpListenerResponse response, Func<JsonObject, Task<JsonObject>> take)
    {
        if (request.Headers["Origin"] != Origin)
        {
            await WriteJsonAsync(response, HttpStatusCode.Forbidden, Error("A request comes from the page itself.")).ConfigureAwait(false);
            return;
        }

        if (!IsContentType(request, "application/json"))
        {
            await WriteJsonAsync(response, HttpStatusCode.UnsupportedMediaType, Error("A request is JSON.")).ConfigureAwait(false);
            return;
        }

        if (await ReadBodyAsync(request).ConfigureAwait(false) is not string body)
        {
            await WriteJsonAsync(response, HttpStatusCode.RequestEntityTooLarge, Error("The request is too big.")).ConfigureAwait(false);
            return;
        }

        JsonObject? message;

        try
        {
            message = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            message = null;
        }

        if (message == null)
        {
            await WriteJsonAsync(response, HttpStatusCode.BadRequest, Error("A request is a JSON object.")).ConfigureAwait(false);
            return;
        }

        try
        {
            await WriteJsonAsync(response, HttpStatusCode.OK, await take(message).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception excp) when (excp is SdpLabException || excp is InvalidOperationException || excp is FormatException)
        {
            await WriteJsonAsync(response, HttpStatusCode.BadRequest, Error(excp.Message)).ConfigureAwait(false);
        }
    }

    private static bool IsContentType(HttpListenerRequest request, string contentType)
        => request.ContentType?.Split(';')[0].Trim().Equals(contentType, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>A request's body as text, or null if it's too big.</summary>
    private static async Task<string?> ReadBodyAsync(HttpListenerRequest request)
    {
        if (request.ContentLength64 > MAX_BODY_LENGTH)
        {
            return null;
        }

        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        var buffer = new char[MAX_BODY_LENGTH + 1];
        var length = await reader.ReadBlockAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
        return length > MAX_BODY_LENGTH ? null : new string(buffer, 0, length);
    }

    /// <summary>
    /// A message from a browser's peer page. A page that needs a session of its own gets a new lab.
    /// </summary>
    private async Task<JsonObject> TakePeerMessageAsync(JsonObject message)
    {
        var lab = _host!.Lab as SdpBrowserLab ?? throw new SdpLabException("The lab's far end isn't a browser.");
        var reply = await lab.TakeMessageAsync(message).ConfigureAwait(false);

        if (lab.IsOver && reply["over"] != null && _host.Renew(lab) is SdpBrowserLab next && next != lab)
        {
            reply = await next.TakeMessageAsync(message).ConfigureAwait(false);
        }

        return reply;
    }

    /// <summary>
    /// A WHIP client's request (RFC 9725): POST an offer, and DELETE the session. There's no trickle ICE or ICE
    /// restart, so no PATCH.
    /// </summary>
    private async Task WhipAsync(HttpListenerRequest request, HttpListenerResponse response, SdpWhipLab lab, string path)
    {
        if (request.Headers["Origin"] is string origin && origin != Origin)
        {
            await WriteTextAsync(response, HttpStatusCode.Forbidden, "The lab doesn't take an offer from a page elsewhere.").ConfigureAwait(false);
            return;
        }

        if (request.HttpMethod == "DELETE" && path != SdpWhipLab.PATH)
        {
            if (path != lab.Resource)
            {
                response.StatusCode = (int)HttpStatusCode.NotFound;
                return;
            }

            await lab.EndAsync().ConfigureAwait(false);
            response.StatusCode = (int)HttpStatusCode.OK;
            return;
        }

        if (request.HttpMethod == "OPTIONS" && path == SdpWhipLab.PATH)
        {
            response.StatusCode = (int)HttpStatusCode.NoContent;
            response.Headers["Accept-Post"] = "application/sdp";
            return;
        }

        if (request.HttpMethod != "POST" || path != SdpWhipLab.PATH)
        {
            response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
            response.Headers["Allow"] = path == SdpWhipLab.PATH ? "POST, OPTIONS" : "DELETE";
            return;
        }

        if (!IsContentType(request, "application/sdp"))
        {
            await WriteTextAsync(response, HttpStatusCode.UnsupportedMediaType, "A WHIP offer is application/sdp.").ConfigureAwait(false);
            return;
        }

        if (await ReadBodyAsync(request).ConfigureAwait(false) is not string sdp)
        {
            await WriteTextAsync(response, HttpStatusCode.RequestEntityTooLarge, "The offer is too big.").ConfigureAwait(false);
            return;
        }

        if (lab.IsOver && _host!.Renew(lab) is SdpWhipLab next)
        {
            lab = next;
        }

        try
        {
            if (await lab.OfferAsync(sdp, request.UserAgent).ConfigureAwait(false) is string answer)
            {
                response.Headers["Location"] = Origin + lab.Resource;
                await WriteTextAsync(response, HttpStatusCode.Created, answer, "application/sdp").ConfigureAwait(false);
            }
            else
            {
                await WriteTextAsync(response, HttpStatusCode.UnprocessableEntity, "The lab couldn't take the offer: its page says why.").ConfigureAwait(false);
            }
        }
        catch (SdpLabException excp)
        {
            await WriteTextAsync(response, HttpStatusCode.Conflict, excp.Message).ConfigureAwait(false);
        }
    }

    private static async Task WriteTextAsync(HttpListenerResponse response, HttpStatusCode status, string text, string contentType = "text/plain; charset=utf-8")
    {
        var body = Encoding.UTF8.GetBytes(text);
        response.StatusCode = (int)status;
        response.ContentType = contentType;
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body).ConfigureAwait(false);
    }

    private static JsonObject Error(string message) => new() { ["error"] = message };

    private static async Task WriteJsonAsync(HttpListenerResponse response, HttpStatusCode status, JsonObject json)
    {
        var body = Encoding.UTF8.GetBytes(json.ToJsonString(SdpTraceFormat.JsonOptions));
        response.StatusCode = (int)status;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body).ConfigureAwait(false);
    }

    /// <summary>
    /// A log's lines, an event each with its number as its ID, and the lab's state when it changes, until the page
    /// goes, the server stops, or the log isn't the page's any more.
    /// </summary>
    /// <param name="isCurrent">Whether the log is still the page's: when it isn't, its last lines are sent, and the
    /// state, and that's the end.</param>
    /// <param name="getState">The lab's state, for a stream that has it.</param>
    private async Task StreamAsync(HttpListenerRequest request, HttpListenerResponse response, SdpLabLog log, Func<bool> isCurrent,
        Func<JsonObject>? getState = null)
    {
        var from = int.TryParse(request.Headers["Last-Event-ID"], out var last) ? last + 1
            : int.TryParse(request.QueryString["from"], out var asked) ? asked : 0;

        response.StatusCode = (int)HttpStatusCode.OK;
        response.ContentType = "text/event-stream; charset=utf-8";
        response.SendChunked = true;

        var stream = response.OutputStream;
        string? lastState = null;
        var ct = _stopping.Token;

        await stream.WriteAsync(Encoding.UTF8.GetBytes("retry: 2000\n\n"), ct).ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            var current = isCurrent();
            var (lines, _, next) = log.Since(from);
            var text = new StringBuilder();

            foreach (var line in lines)
            {
                text.Append("id: ").Append(from++).Append("\ndata: ").Append(line).Append("\n\n");
            }

            var state = getState?.Invoke().ToJsonString(SdpTraceFormat.JsonOptions);

            if (state != null && state != lastState)
            {
                lastState = state;
                text.Append("event: lab\ndata: ").Append(state).Append("\n\n");
            }

            if (text.Length > 0)
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(text.ToString()), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            if (!current)
            {
                return;
            }

            var woke = await Task.WhenAny(next, Task.Delay(KEEP_ALIVE, ct)).ConfigureAwait(false);

            if (woke != next && !ct.IsCancellationRequested)
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(": still here\n\n"), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// One of the page's files, by name, or null if there's no such file. Names are the page folder's: no
    /// folders, so a path can't reach anything else.
    /// </summary>
    internal static byte[]? ReadPageFile(string name)
    {
        if (name.Contains('/') || name.Contains('\\') || name.Contains(".."))
        {
            return null;
        }

        using var stream = typeof(SdpViewServer).Assembly.GetManifestResourceStream(RESOURCE_PREFIX + name);

        if (stream == null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public void Dispose()
    {
        _stopping.Cancel();

        if (_listener.IsListening)
        {
            _listener.Stop();
        }

        _listener.Close();
        _stopping.Dispose();
    }
}
