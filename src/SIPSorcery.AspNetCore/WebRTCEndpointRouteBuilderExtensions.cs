//-----------------------------------------------------------------------------
// Filename: WebRTCEndpointRouteBuilderExtensions.cs
//
// Description: MapWebRTC, which maps an ASP.NET Core endpoint that signals a
// new WebRTC peer connection over a web socket.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 18 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace SIPSorcery.Net;

/// <summary>
/// Maps ASP.NET Core endpoints that set up WebRTC peer connections for web socket clients, such as
/// browsers.
/// </summary>
public static class WebRTCEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps an endpoint that accepts a web socket and signals a new peer connection over it, as
    /// <see cref="WebRTCWebSocketPeerAspNet"/> does: SDP offers and answers and ICE candidates as JSON.
    /// A request that isn't a web socket request gets 400 Bad Request. Web sockets must be enabled
    /// first, with <c>app.UseWebSockets()</c>.
    /// </summary>
    /// <param name="endpoints">The app or route group to add the endpoint to.</param>
    /// <param name="pattern">The route pattern, for example "/ws".</param>
    /// <param name="createPeerConnection">Creates the peer connection, with its configuration, for each
    /// web socket.</param>
    /// <param name="configure">Optional. Sets the signalling options, once, for every connection. The
    /// defaults send the first offer and end signalling once the peer connection is connected.</param>
    /// <returns>The endpoint's builder, for conventions such as RequireAuthorization.</returns>
    public static IEndpointConventionBuilder MapWebRTC(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Func<Task<RTCPeerConnection>> createPeerConnection,
        Action<WebRTCWebSocketPeerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(createPeerConnection);

        return endpoints.MapWebRTC(pattern, _ => createPeerConnection(), configure);
    }

    /// <summary>
    /// Maps an endpoint that accepts a web socket and signals a new peer connection over it, as
    /// <see cref="WebRTCWebSocketPeerAspNet"/> does: SDP offers and answers and ICE candidates as JSON.
    /// A request that isn't a web socket request gets 400 Bad Request. Web sockets must be enabled
    /// first, with <c>app.UseWebSockets()</c>.
    /// </summary>
    /// <param name="endpoints">The app or route group to add the endpoint to.</param>
    /// <param name="pattern">The route pattern, for example "/ws".</param>
    /// <param name="createPeerConnection">Creates the peer connection, with its configuration, for each
    /// web socket. It gets the request's context, for example to read the query string or the user.</param>
    /// <param name="configure">Optional. Sets the signalling options, once, for every connection. The
    /// defaults send the first offer and end signalling once the peer connection is connected.</param>
    /// <returns>The endpoint's builder, for conventions such as RequireAuthorization.</returns>
    public static IEndpointConventionBuilder MapWebRTC(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Func<HttpContext, Task<RTCPeerConnection>> createPeerConnection,
        Action<WebRTCWebSocketPeerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(createPeerConnection);

        var options = new WebRTCWebSocketPeerOptions();
        configure?.Invoke(options);

        RequestDelegate handler = context => SignalAsync(context, createPeerConnection, options);

        return endpoints.Map(pattern, handler);
    }

    private static async Task SignalAsync(
        HttpContext context,
        Func<HttpContext, Task<RTCPeerConnection>> createPeerConnection,
        WebRTCWebSocketPeerOptions options)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var webSocket = await context.WebSockets.AcceptWebSocketAsync();

        // The peer copies the options, so this connection can't change them for the others.
        var peer = new WebRTCWebSocketPeerAspNet(webSocket, () => createPeerConnection(context), options);

        await peer.Run(context.RequestAborted);
    }
}
