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
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 3.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Diagnostics;
using System.Net;
using System.Text;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpViewServer : IDisposable
{
    public const int DEFAULT_PORT = 8090;

    /// <summary>The trace's path on the server.</summary>
    public const string TRACE_PATH = "/trace.jsonl";

    /// <summary>The prefix of the page's files among the CLI's embedded resources.</summary>
    private const string RESOURCE_PREFIX = "SdpPage/";

    private static readonly Dictionary<string, string> _contentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
    };

    private readonly HttpListener _listener = new();
    private readonly byte[] _trace;
    private readonly string _traceName;

    /// <param name="port">The localhost port.</param>
    /// <param name="trace">The trace's text.</param>
    /// <param name="traceName">The file name the page saves the trace as.</param>
    public SdpViewServer(int port, string trace, string traceName)
    {
        Url = $"http://localhost:{port}/";
        _trace = Encoding.UTF8.GetBytes(trace);
        _traceName = traceName;
    }

    public string Url { get; }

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

            _ = Task.Run(() => Handle(context));
        }
    }

    private void Handle(HttpListenerContext context)
    {
        var response = context.Response;

        try
        {
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; img-src 'self' data:";

            var method = context.Request.HttpMethod;

            if (method != "GET" && method != "HEAD")
            {
                response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                response.Headers["Allow"] = "GET, HEAD";
                return;
            }

            var path = context.Request.Url?.AbsolutePath ?? "/";
            byte[]? body;
            string contentType;

            if (path == TRACE_PATH)
            {
                body = _trace;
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
        catch (Exception excp) when (excp is HttpListenerException || excp is IOException || excp is ObjectDisposedException)
        {
            // The browser went away mid-response.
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
        if (_listener.IsListening)
        {
            _listener.Stop();
        }

        _listener.Close();
    }
}
