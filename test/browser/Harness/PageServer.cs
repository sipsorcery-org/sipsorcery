//-----------------------------------------------------------------------------
// Filename: PageServer.cs
//
// Description: Serves the browser side of the interop tests on localhost.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// Serves harness.html on http://localhost, which is a secure context, so the page has the whole
    /// WebRTC API without TLS. Everything else, signalling included, goes through WebDriver.
    /// </summary>
    public sealed class PageServer : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        private readonly byte[] _page;

        public string Url { get; }

        public PageServer()
        {
            using (var stream = typeof(PageServer).Assembly.GetManifestResourceStream("harness.html")
                ?? throw new InvalidOperationException("The harness.html resource is missing."))
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                _page = buffer.ToArray();
            }

            int port = FreePort();
            Url = $"http://localhost:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception) when (!_listener.IsListening)
                {
                    return;
                }
                catch (HttpListenerException)
                {
                    continue;
                }

                try
                {
                    var response = context.Response;
                    if (context.Request.Url?.AbsolutePath == "/")
                    {
                        response.ContentType = "text/html; charset=utf-8";
                        response.Headers["Cache-Control"] = "no-store";
                        response.ContentLength64 = _page.Length;
                        await response.OutputStream.WriteAsync(_page).ConfigureAwait(false);
                    }
                    else
                    {
                        response.StatusCode = (int)HttpStatusCode.NotFound;
                    }
                    response.Close();
                }
                catch (Exception)
                {
                    // A browser that gave up on a request: nothing to do.
                }
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            _listener.Close();
        }
    }
}
