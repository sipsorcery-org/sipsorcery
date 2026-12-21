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
// A POST must be JSON and come from the page: a page elsewhere can send a
// form to localhost, but not with this Origin or this content type.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 3.
// 21 Dec 2026  Aaron Clauson   The lab's state, events and actions, for step 4.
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

    /// <summary>The prefix of the page's files among the CLI's embedded resources.</summary>
    private const string RESOURCE_PREFIX = "SdpPage/";

    /// <summary>The largest action the lab takes: an SDP edited by hand is the most of one.</summary>
    private const int MAX_ACTION_LENGTH = 256 * 1024;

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
    private readonly SdpLab? _lab;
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
    public SdpViewServer(int port, SdpLab lab, string traceName)
    {
        Url = $"http://localhost:{port}/";
        Origin = $"http://localhost:{port}";
        _lab = lab;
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

            if (_lab != null && path == LAB_PATH && method == "POST")
            {
                await ActAsync(context.Request, response).ConfigureAwait(false);
                return;
            }

            if (method != "GET" && method != "HEAD")
            {
                response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                response.Headers["Allow"] = _lab != null && path == LAB_PATH ? "GET, HEAD, POST" : "GET, HEAD";
                return;
            }

            if (_lab != null && path == LAB_EVENTS_PATH && method == "GET")
            {
                await StreamAsync(context.Request, response).ConfigureAwait(false);
                return;
            }

            byte[]? body;
            string contentType;

            if (_lab != null && path == LAB_PATH)
            {
                body = Encoding.UTF8.GetBytes(_lab.State().ToJsonString(SdpTraceFormat.JsonOptions));
                contentType = "application/json; charset=utf-8";
            }
            else if (path == TRACE_PATH)
            {
                body = _trace ?? Encoding.UTF8.GetBytes(_lab!.Log.Text);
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
    /// An action from the page, if it's from the page: JSON, from this origin.
    /// </summary>
    private async Task ActAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (request.Headers["Origin"] != Origin)
        {
            await WriteJsonAsync(response, HttpStatusCode.Forbidden, Error("An action comes from the lab's own page.")).ConfigureAwait(false);
            return;
        }

        if (request.ContentType?.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase) != true)
        {
            await WriteJsonAsync(response, HttpStatusCode.UnsupportedMediaType, Error("An action is JSON.")).ConfigureAwait(false);
            return;
        }

        if (request.ContentLength64 > MAX_ACTION_LENGTH)
        {
            await WriteJsonAsync(response, HttpStatusCode.RequestEntityTooLarge, Error("The action is too big.")).ConfigureAwait(false);
            return;
        }

        JsonObject? action;

        try
        {
            using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
            var buffer = new char[MAX_ACTION_LENGTH + 1];
            var length = await reader.ReadBlockAsync(buffer, 0, buffer.Length).ConfigureAwait(false);

            if (length > MAX_ACTION_LENGTH)
            {
                await WriteJsonAsync(response, HttpStatusCode.RequestEntityTooLarge, Error("The action is too big.")).ConfigureAwait(false);
                return;
            }

            action = JsonNode.Parse(new string(buffer, 0, length)) as JsonObject;
        }
        catch (JsonException)
        {
            action = null;
        }

        if (action == null)
        {
            await WriteJsonAsync(response, HttpStatusCode.BadRequest, Error("An action is a JSON object.")).ConfigureAwait(false);
            return;
        }

        try
        {
            var state = await _lab!.ActAsync(action).ConfigureAwait(false);
            await WriteJsonAsync(response, HttpStatusCode.OK, state).ConfigureAwait(false);
        }
        catch (Exception excp) when (excp is SdpLabException || excp is InvalidOperationException || excp is FormatException)
        {
            await WriteJsonAsync(response, HttpStatusCode.BadRequest, Error(excp.Message)).ConfigureAwait(false);
        }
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
    /// The trace's lines, an event each with its number as its ID, and the lab's state when it changes, until the
    /// page goes or the server stops.
    /// </summary>
    private async Task StreamAsync(HttpListenerRequest request, HttpListenerResponse response)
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
            var (lines, _, next) = _lab!.Log.Since(from);
            var text = new StringBuilder();

            foreach (var line in lines)
            {
                text.Append("id: ").Append(from++).Append("\ndata: ").Append(line).Append("\n\n");
            }

            var state = _lab.State().ToJsonString(SdpTraceFormat.JsonOptions);

            if (state != lastState)
            {
                lastState = state;
                text.Append("event: lab\ndata: ").Append(state).Append("\n\n");
            }

            if (text.Length > 0)
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(text.ToString()), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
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
