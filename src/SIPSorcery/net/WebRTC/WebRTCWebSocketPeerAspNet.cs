//-----------------------------------------------------------------------------
// Filename: WebRTCWebSocketPeerAspNet.cs
//
// Description: This class is NOT a required component for using WebRTC. It is a
// convenience class provided to assist when using a web socket server for the
// WebRTC signalling.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 09 Apr 2025	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Net;

/// <summary>
/// This class is NOT a required component for using WebRTC. It is a convenience
/// class that signals a peer connection over a web socket, such as one an ASP.NET
/// Core server accepts: SDP offers and answers and ICE candidates as JSON. The
/// SIPSorcery.AspNetCore package's MapWebRTC sets one up for an endpoint.
/// </summary>
public class WebRTCWebSocketPeerAspNet
{
    private static readonly ILogger _logger = LogFactory.CreateLogger<WebRTCWebSocketPeerAspNet>();

    /// <summary>
    /// The largest message, in bytes, accepted from the web socket. A larger one ends signalling.
    /// </summary>
    private const int MAX_MESSAGE_SIZE = 1024 * 1024;

    /// <summary>
    /// The text message sent as a keepalive, and ignored when received.
    /// </summary>
    private const string KEEPALIVE_MESSAGE = "ping";

    private RTCConfiguration _peerConnectionConfig;
    private RTCPeerConnection _pc;
    public RTCPeerConnection RTCPeerConnection => _pc;

    private readonly WebSocket _webSocket;
    private readonly WebRTCWebSocketPeerOptions _options;
    private readonly CancellationTokenSource _cts;

    // A web socket takes one send at a time, and ICE candidates, answers and keepalives can coincide.
    private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);

    // Set by the keepalive constructor parameter, which pings every KeepAliveTime.
    private readonly bool _pingEveryKeepAliveTime;

    /// <summary>
    /// How often a "ping" text message is sent when the keepalive constructor parameter is set. With
    /// <see cref="WebRTCWebSocketPeerOptions"/>, set <see cref="WebRTCWebSocketPeerOptions.PingInterval"/> instead.
    /// </summary>
    public TimeSpan KeepAliveTime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Optional property to allow the peer connection SDP offer options to be set.
    /// </summary>
    public RTCOfferOptions OfferOptions
    {
        get => _options.OfferOptions;
        set => _options.OfferOptions = value;
    }

    /// <summary>
    /// Optional property to allow the peer connection SDP answer options to be set.
    /// </summary>
    public RTCAnswerOptions AnswerOptions
    {
        get => _options.AnswerOptions;
        set => _options.AnswerOptions = value;
    }

    /// <summary>
    /// Optional filter that can be applied to remote ICE candidates. The filter is
    /// primarily intended for use in testing. In real application scenarios it's
    /// normally desirable to accept all remote ICE candidates.
    /// </summary>
    public Func<RTCIceCandidateInit, bool> FilterRemoteICECandidates
    {
        get => _options.FilterRemoteICECandidates;
        set => _options.FilterRemoteICECandidates = value;
    }

    public Func<RTCConfiguration, Task<RTCPeerConnection>> CreatePeerConnection;

    public event Action OnRTCPeerConnectionConnected;

    /// <summary>
    /// Raised with an exception from the web socket that would otherwise go unseen: a failure to send
    /// a local ICE candidate or a keepalive, or an error that ends the receive loop.
    /// </summary>
    public event Action<Exception> OnSignallingException;

    /// <summary>
    /// Creates a signalling peer that exchanges SDP and ICE candidates as JSON over a web socket.
    /// </summary>
    /// <param name="webSocket">The web socket to signal over.</param>
    /// <param name="createPeerConnection">Creates the peer connection, with its configuration, when
    /// <see cref="Run(CancellationToken)"/> starts.</param>
    /// <param name="options">Optional. The defaults send the first offer and end signalling once the
    /// peer connection is connected.</param>
    public WebRTCWebSocketPeerAspNet(
        WebSocket webSocket,
        Func<Task<RTCPeerConnection>> createPeerConnection,
        WebRTCWebSocketPeerOptions options = null)
    {
        if (createPeerConnection == null)
        {
            throw new ArgumentNullException(nameof(createPeerConnection));
        }

        _webSocket = webSocket ?? throw new ArgumentNullException(nameof(webSocket));
        CreatePeerConnection = _ => createPeerConnection();
        _options = options?.Copy() ?? new WebRTCWebSocketPeerOptions();
        _cts = new CancellationTokenSource();
    }

    /// <summary>
    /// Creates a signalling peer that exchanges SDP and ICE candidates as JSON over a web socket.
    /// </summary>
    /// <param name="webSocket">The web socket to signal over.</param>
    /// <param name="createPeerConnection">Creates the peer connection when <see cref="Run()"/> starts.</param>
    /// <param name="peerConnectionConfig">The configuration passed to <paramref name="createPeerConnection"/>.</param>
    /// <param name="peerRole">Offer to send the first offer, answer to wait for one.</param>
    /// <param name="keepalive">If false, signalling ends and the web socket is dropped once the peer
    /// connection is connected. If true, the web socket stays open, with a "ping" text message sent every
    /// <see cref="KeepAliveTime"/>, until the remote party closes it or the peer connection closes. Later
    /// offers and answers can then be exchanged over it to renegotiate.</param>
    /// <param name="cancellationToken">Optional token that closes the web socket when cancelled, for
    /// example on host shutdown.</param>
    public WebRTCWebSocketPeerAspNet(
        WebSocket webSocket,
        Func<RTCConfiguration, Task<RTCPeerConnection>> createPeerConnection,
        RTCConfiguration peerConnectionConfig,
        RTCSdpType peerRole,
        bool keepalive = false,
        CancellationToken cancellationToken = default
        )
    {
        _webSocket = webSocket;
        CreatePeerConnection = createPeerConnection;
        _peerConnectionConfig = peerConnectionConfig;
        _options = new WebRTCWebSocketPeerOptions
        {
            SendOffer = peerRole == RTCSdpType.offer,
            KeepOpen = keepalive,
        };
        _pingEveryKeepAliveTime = keepalive;
        _cts = new CancellationTokenSource();

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => _ = CloseReportingErrors());
        }
    }

    /// <summary>
    /// Creates the peer connection and signals for it until signalling ends: once it's connected,
    /// or, with <see cref="WebRTCWebSocketPeerOptions.KeepOpen"/>, once the remote party closes the
    /// web socket or the peer connection closes.
    /// </summary>
    public Task Run() => Run(CancellationToken.None);

    /// <summary>
    /// Creates the peer connection and signals for it until signalling ends: once it's connected,
    /// or, with <see cref="WebRTCWebSocketPeerOptions.KeepOpen"/>, once the remote party closes the
    /// web socket or the peer connection closes.
    /// </summary>
    /// <param name="cancellationToken">Closes the web socket and ends signalling when cancelled, for
    /// example ASP.NET Core's HttpContext.RequestAborted. The peer connection is left as it is.</param>
    public async Task Run(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            await CloseReportingErrors().ConfigureAwait(false);
            return;
        }

        using var cancellation = cancellationToken.Register(() => _ = CloseReportingErrors());

        _logger.LogDebug("Web socket client connection established.");

        _pc = await CreatePeerConnection(_peerConnectionConfig);

        _pc.onicecandidate += async (iceCandidate) =>
        {
            _logger.LogDebug("Got local ICE candidate, {Candidate}.", iceCandidate.candidate);

            // Only send ICE candidates once the remote peer's offer or answer has arrived.
            if (_pc.signalingState == RTCSignalingState.have_remote_offer ||
                (_pc.signalingState == RTCSignalingState.stable && _pc.remoteDescription != null))
            {
                // Check the web socket can still send in case the client closed it.
                if (_webSocket.State == WebSocketState.Open && !_cts.IsCancellationRequested)
                {
                    try
                    {
                        await SendMessageAsync(iceCandidate.toJSON()).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning("{caller} failed to send a local ICE candidate. {ErrorMessage}", nameof(WebRTCWebSocketPeerAspNet), ex.Message);
                        OnSignallingException?.Invoke(ex);
                    }
                }
            }
        };

        _pc.onconnectionstatechange += (state) =>
        {
            _logger.LogDebug("{caller} peer connection state changed to {state}.", nameof(WebRTCWebSocketPeerAspNet),  state);

            if(state == RTCPeerConnectionState.connected)
            {
                OnRTCPeerConnectionConnected?.Invoke();

                // Kept open, the web socket can carry later offers and answers.
                if (!_options.KeepOpen)
                {
                    _cts.Cancel();
                }
            }
            else if (state == RTCPeerConnectionState.closed)
            {
                // Nothing is left to signal for.
                _ = CloseReportingErrors();
            }
        };

        if (_options.SendOffer)
        {
            await SendOffer();
        }

        var pingInterval = _pingEveryKeepAliveTime ? KeepAliveTime : _options.PingInterval;
        if (pingInterval > TimeSpan.Zero)
        {
            _ = Task.Run(() => SendKeepalivesAsync(pingInterval.Value));
        }

        // Start the web socket receiving loop.
        await StartReceivingAsync(_cts.Token);
    }

    private async Task SendKeepalivesAsync(TimeSpan interval)
    {
        try
        {
            while (!_cts.IsCancellationRequested && _webSocket.State == WebSocketState.Open)
            {
                await Task.Delay(interval, _cts.Token).ConfigureAwait(false);

                if (_webSocket.State != WebSocketState.Open)
                {
                    break;
                }

                _logger.LogTrace("Sending signaling channel keep alive 'ping'.");
                await SendMessageAsync(KEEPALIVE_MESSAGE).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Signalling has ended.
        }
        catch (Exception ex) when (_webSocket.State != WebSocketState.Open)
        {
            // The web socket closed under the send: the receive loop reports how it ended.
            _logger.LogDebug("{caller} keepalive stopped, web socket {State}. {ErrorMessage}", nameof(WebRTCWebSocketPeerAspNet), _webSocket.State, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("{caller} failed to send a keepalive. {ErrorMessage}", nameof(WebRTCWebSocketPeerAspNet), ex.Message);
            OnSignallingException?.Invoke(ex);
        }
    }

    /// <summary>
    /// Closes the web socket from an event handler or callback, where an exception would otherwise
    /// go unseen or end the process: one is raised on <see cref="OnSignallingException"/> instead.
    /// </summary>
    private async Task CloseReportingErrors()
    {
        try
        {
            await Close().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("{caller} failed to close the web socket. {ErrorMessage}", nameof(WebRTCWebSocketPeerAspNet), ex.Message);
            OnSignallingException?.Invoke(ex);
        }
    }

    private async Task SendOffer()
    {
        _logger.LogDebug("Generating SDP offer to send to web socket client.");

        var offerSdp = _pc.createOffer(OfferOptions);
        await _pc.setLocalDescription(offerSdp);

        _logger.LogDebug("Sending SDP offer to web socket client.");

        try
        {
            await SendMessageAsync(offerSdp.toJSON());
        }
        catch (Exception ex)
        {
            _logger.LogError("An error has occurred sending web socket message to client.\n{Exception}.", ex);
        }
    }

    private async Task StartReceivingAsync(CancellationToken cancellationToken)
    {
        _logger.LogDebug("{name} commenced start receiving.", nameof(WebRTCWebSocketPeerAspNet));

        var buffer = new byte[1024 * 4];

        // A message can arrive in more than one frame and be larger than the buffer, an offer often is.
        using var message = new MemoryStream();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var receiveResult = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                if (receiveResult.MessageType == WebSocketMessageType.Close)
                {
                    _logger.LogDebug("{name} close message received from remote web socket client.", nameof(WebRTCWebSocketPeerAspNet));

                    await Close();
                    break;
                }

                message.Write(buffer, 0, receiveResult.Count);

                if (message.Length > MAX_MESSAGE_SIZE)
                {
                    _logger.LogWarning("{name} ending signalling, a web socket message was larger than {MaxSize} bytes.", nameof(WebRTCWebSocketPeerAspNet), MAX_MESSAGE_SIZE);

                    _cts.Cancel();
                    break;
                }

                if (receiveResult.EndOfMessage)
                {
                    var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                    message.SetLength(0);

                    await OnMessage(text);
                }
            }
        }
        catch (System.OperationCanceledException)
        {
            _logger.LogDebug("{caller} stopped due to application cancellation request.", nameof(StartReceivingAsync));
        }
        catch (Exception ex)
        {
            _logger.LogError("Error while receiving WebSocket message: {Exception}", ex.ToString());
            OnSignallingException?.Invoke(ex);
        }
    }

    private async Task OnMessage(string message)
    {
        if (message == KEEPALIVE_MESSAGE)
        {
            _logger.LogTrace("Received signaling channel keep alive 'ping'.");
            return;
        }

        _logger.LogDebug("Received message: {Message}", message);

        if (RTCIceCandidateInit.TryParse(message, out var iceCandidateInit))
        {
            _logger.LogDebug("Got remote ICE candidate.");

            bool useCandidate = true;
            if (FilterRemoteICECandidates != null && !string.IsNullOrWhiteSpace(iceCandidateInit.candidate))
            {
                useCandidate = FilterRemoteICECandidates(iceCandidateInit);
            }

            if (!useCandidate)
            {
                _logger.LogDebug("Excluding ICE candidate due to filter: {Candidate}", iceCandidateInit.candidate);
            }
            else
            {
                _pc.addIceCandidate(iceCandidateInit);
            }
        }
        else if (RTCSessionDescriptionInit.TryParse(message, out var descriptionInit))
        {
            _logger.LogDebug("Got remote SDP, type {DescriptionType}.", descriptionInit.type);

            var result = _pc.setRemoteDescription(descriptionInit);
            if (result != SetDescriptionResultEnum.OK)
            {
                _logger.LogWarning("Failed to set remote description, {Result}\n{remoteSDP}.", result, descriptionInit.sdp);
                _pc.Close("failed to set remote description");
                await this.Close();
            }
            else
            {
                if (_pc.signalingState == RTCSignalingState.have_remote_offer)
                {
                    var answerSdp = _pc.createAnswer(AnswerOptions);
                    await _pc.setLocalDescription(answerSdp).ConfigureAwait(false);

                    _logger.LogDebug("Sending SDP answer to client.");
                    await SendMessageAsync(answerSdp.toJSON());
                }
            }
        }
        else
        {
            _logger.LogWarning("WebSocket server could not parse JSON message. {MessageData}", message);
        }
    }

    public async Task Close()
    {
        _logger.LogDebug("WebSocket connection closed.");

        // Cancel the receive loop.
        if (!_cts.IsCancellationRequested)
        {
            _cts.Cancel();
        }

        // Close received: the remote party's close gets its reply, so the close is clean at both ends.
        if (_webSocket.State == WebSocketState.Open || _webSocket.State == WebSocketState.CloseReceived)
        {
            await _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed by the server", CancellationToken.None);
        }
    }

    /// <summary>
    /// Helper method to send a string message to the WebSocket connection.
    /// </summary>
    private async Task SendMessageAsync(string message)
    {
        _logger.LogDebug("{name} sending message to remote web socket client.", nameof(WebRTCWebSocketPeerAspNet));

        var messageBytes = Encoding.UTF8.GetBytes(message);
        var messageSegment = new ArraySegment<byte>(messageBytes);

        await _sendLock.WaitAsync().ConfigureAwait(false);

        try
        {
            await _webSocket.SendAsync(messageSegment, WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
