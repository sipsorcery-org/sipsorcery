# SIPSorcery.AspNetCore

ASP.NET Core endpoints for [SIPSorcery](https://github.com/sipsorcery-org/sipsorcery) WebRTC.
`MapWebRTC` maps an endpoint that accepts a web socket, from a browser or any other client, and
signals a new SIPSorcery peer connection over it: SDP offers and answers and ICE candidates, as
JSON.

It's a separate package so that apps using SIPSorcery outside ASP.NET Core don't need the ASP.NET
Core runtime.

## Use

```csharp
using SIPSorcery.Net;

var app = WebApplication.CreateBuilder(args).Build();

app.UseWebSockets();
app.MapWebRTC("/ws", CreatePeerConnection);

app.Run();

static Task<RTCPeerConnection> CreatePeerConnection()
{
    var pc = new RTCPeerConnection(new RTCConfiguration { X_ICEIncludeAllInterfaceAddresses = true });
    // Add tracks and handlers here.
    return Task.FromResult(pc);
}
```

For each web socket, the endpoint creates a peer connection, sends its offer, adds the answer and
ICE candidates the client sends back, and returns once signalling ends. A request that isn't a web
socket request gets 400 Bad Request. Signalling ends when the request is aborted, for example on
host shutdown, and the peer connection is left as it is.

`MapWebRTC` returns the endpoint's builder, so the usual conventions apply:

```csharp
app.MapWebRTC("/ws", CreatePeerConnection).RequireAuthorization();
```

The factory can take the request's `HttpContext`, for example to read the query string or the user:

```csharp
app.MapWebRTC("/ws", context => CreatePeerConnection(context.Request.Query["codec"]));
```

## Options

```csharp
app.MapWebRTC("/ws", CreatePeerConnection, options =>
{
    options.KeepOpen = true;
});
```

| Option | Default | |
|---|---|---|
| `SendOffer` | `true` | This end sends the first offer. False waits for one from the client. |
| `KeepOpen` | `false` | Keeps the web socket open once the peer connection is connected, so later offers and answers can renegotiate it. Otherwise signalling ends then. |
| `PingInterval` | none | Sends a `"ping"` text message this often, for proxies that close idle connections. ASP.NET Core already sends web socket keepalive frames, every `WebSocketOptions.KeepAliveInterval`. |
| `OfferOptions`, `AnswerOptions` | none | Passed to `createOffer` and `createAnswer`. |
| `FilterRemoteICECandidates` | none | Drops remote candidates it returns false for. Meant for testing. |

The options are set once, for every connection.

## The client

The messages are JSON as the browser's `RTCSessionDescription` and `RTCIceCandidate` give it, so a
browser page needs little more than this:

```javascript
const pc = new RTCPeerConnection();
const ws = new WebSocket(`wss://${location.host}/ws`);

pc.onicecandidate = evt => evt.candidate && ws.send(JSON.stringify(evt.candidate));

ws.onmessage = async evt => {
    if (evt.data === "ping") return;
    const msg = JSON.parse(evt.data);
    if (msg.candidate) {
        await pc.addIceCandidate(msg);
    } else if (msg.sdp) {
        await pc.setRemoteDescription(msg);
        if (msg.type === "offer") {
            await pc.setLocalDescription(await pc.createAnswer());
            ws.send(JSON.stringify(pc.localDescription));
        }
    }
};
```

With `KeepOpen`, the page can renegotiate by sending an offer of its own:

```javascript
await pc.setLocalDescription(await pc.createOffer());
ws.send(JSON.stringify(pc.localDescription));
```
