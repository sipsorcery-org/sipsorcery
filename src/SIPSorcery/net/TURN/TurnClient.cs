  //-----------------------------------------------------------------------------
// Filename: TurnClient.cs
//
// Description: TURN client implementation. Initial use case is to allocate a relay
// socket on a TURN server for use on a SIP call.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 14 Aug 2025  Aaron Clauson   Created, Wexford, Ireland.
// 02 Jan 2027  Claude          Rebuilt on TurnClientAllocation, which ICE uses too.
//
// License: 
// BSD 3-Clause "New" or "Revised" License and the additional
// BDS BY-NC-SA restriction, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

/// <summary>
/// Gets a relay address on a TURN server for a call without ICE, from the RTP channel's own socket, and keeps
/// it until the channel closes. The requests, the permissions, the channel and the framing of the relayed data
/// are <see cref="TurnClientAllocation"/>'s.
/// </summary>
/// <remarks>
/// The server is only reached over UDP.
/// </remarks>
public class TurnClient : ITurnAllocationHost
{
    private const int ALLOCATE_DEFAULT_TIMEOUT_MILLISECONDS = 5000;

    /// <summary>How often to look at whether the Allocate is due to be sent, and has been answered.</summary>
    private const int ALLOCATE_CHECK_PERIOD_MILLISECONDS = 50;

    /// <summary>
    /// How often to look at whether the requests for permissions and the channel are due to be sent. It's the
    /// first retransmission's wait.
    /// </summary>
    private const int KEEP_ALIVE_PERIOD_MILLISECONDS = IceServer.INITIAL_RTO_MILLISECONDS;

    /// <summary>
    /// The allocation's own refresh is looked at once in this many times, so every 2 s, as ICE does. An allocation
    /// with a lifetime of under a minute is refreshed each time.
    /// </summary>
    private const int ALLOCATION_REFRESH_TICKS = 4;

    private static readonly ILogger logger = LogFactory.CreateLogger<TurnClient>();

    private readonly IceServerResolver _iceServerResolver = new IceServerResolver();

    private IceServer _iceServer;
    public IceServer IceServer => _iceServer;

    private RTPChannel _rtpChannel;

    /// <summary>The peers the application asked for permissions for, by address.</summary>
    private readonly ConcurrentDictionary<IPAddress, IPEndPoint> _peers = new ConcurrentDictionary<IPAddress, IPEndPoint>();

    /// <summary>The peer data was last sent to, which gets a channel.</summary>
    private volatile IPEndPoint _mediaPeer;

    private readonly object _timerLock = new object();
    private Timer _keepAliveTimer;
    private int _ticks;
    private bool _hasGivenUpRefreshing;
    private int _lastChannelNumber = TurnChannelData.MIN_CHANNEL_NUMBER - 1;

    /// <summary>The clock the allocation's times are taken from, UTC, which a test can set.</summary>
    internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// This event gets fired when a request is sent to the TURN server.
    /// The event is for diagnostic purposes only.
    /// Parameters:
    ///  - STUNMessage: The STUN message that was sent.
    ///  - IPEndPoint: The remote end point the STUN message was sent to.
    ///  - bool: True if the message was sent via a TURN server relay.
    /// </summary>
    public event Action<STUNMessage, IPEndPoint, bool> OnStunMessageSent;

    public TurnClient(string turnServerUrl)
    {
        _iceServerResolver.Clock = () => Clock();
        _iceServerResolver.TurnHost = this;
        _iceServerResolver.InitialiseIceServers([RTCIceServer.Parse(turnServerUrl)], RTCIceTransportPolicy.all);
    }

    /// <summary>
    /// Sets the RTP channel whose socket the relay is for. An allocation belongs to the socket it was made from
    /// (RFC 8656 Section 3.2), so one made for another channel is forgotten.
    /// </summary>
    public void SetRtpChannel(RTPChannel rtpChannel)
    {
        var previous = _rtpChannel;

        if (previous != null)
        {
            Detach(previous);

            if (previous != rtpChannel)
            {
                _iceServer?.Allocation.Forget();
                _peers.Clear();
                _mediaPeer = null;
            }
        }

        _rtpChannel = rtpChannel;
        _rtpChannel.TurnClient = this;
        _rtpChannel.OnStunMessageReceived += GotStunMessage;
        _rtpChannel.OnClosed += OnClosed;

        if (_iceServer?.RelayEndPoint != null)
        {
            StartKeepAlive();
        }
    }

    /// <summary>
    /// Allocates (or returns cached) TURN relayed endpoint.
    /// </summary>
    public async Task<IPEndPoint> GetRelayEndPoint(int timeoutMilliseconds = ALLOCATE_DEFAULT_TIMEOUT_MILLISECONDS, CancellationToken cancellationToken = default)
    {
        if (_iceServer?.RelayEndPoint != null)
        {
            // Already resolved and allocated, perhaps by an answer that came after an earlier call gave up.
            StartKeepAlive();
            return _iceServer.RelayEndPoint;
        }

        if (_iceServer == null)
        {
            await _iceServerResolver.WaitForAllIceServersAsync(TimeSpan.FromMilliseconds(timeoutMilliseconds)).ConfigureAwait(false);

            var iceServer = _iceServerResolver.IceServers.Values.FirstOrDefault();

            if (iceServer != null && !iceServer.IsUdp)
            {
                logger.LogWarning("The TURN client only supports UDP, and will use it for {Uri}.", iceServer.Uri);
                iceServer.UseUdp = true;
            }

            _iceServer = iceServer;
        }

        if (_iceServer == null)
        {
            logger.LogWarning("No TURN server was available to allocate a relay endpoint.");
            return null;
        }
        else if (_iceServer.ServerEndPoint == null)
        {
            logger.LogWarning("The TURN server end point was not available for {uri}.", _iceServer.Uri);
            return null;
        }

        // An Allocate from an earlier call that wasn't answered in time has its time over again.
        _iceServer.RestartRequest();

        var elapsed = Stopwatch.StartNew();

        while (_iceServer.RelayEndPoint == null && !cancellationToken.IsCancellationRequested)
        {
            if (elapsed.ElapsedMilliseconds > timeoutMilliseconds)
            {
                logger.LogWarning("TURN allocate timed out.");
                break;
            }

            if (_iceServer.ErrorResponseCount >= IceServer.MAX_ERRORS)
            {
                // The server keeps refusing the Allocate, e.g. the credentials are wrong or expired.
                logger.LogWarning("TURN allocate to {Uri} abandoned after {ErrorResponseCount} error responses.", _iceServer.Uri, _iceServer.ErrorResponseCount);
                break;
            }

            _iceServer.Allocation.AllocateIfDue();

            await Task.Delay(ALLOCATE_CHECK_PERIOD_MILLISECONDS, cancellationToken).ConfigureAwait(false);
        }

        if (_iceServer.RelayEndPoint == null)
        {
            logger.LogWarning("TURN allocate failed to get a relay endpoint.");
        }
        else
        {
            logger.LogInformation("TURN allocate succeeded, relay endpoint is {relayEndPoint}.", _iceServer.RelayEndPoint);
            StartKeepAlive();
        }

        return _iceServer.RelayEndPoint;
    }

    /// <summary>
    /// Asks the TURN server for a permission for a peer, without which it drops what the peer sends to the relay
    /// address. Only the peer's address matters, not its port (RFC 8656 Section 9). The permission is refreshed
    /// until the channel closes.
    /// </summary>
    /// <returns>The result of the send, not the server's response.</returns>
    public SocketError CreatePermission(IPEndPoint remoteEndPoint)
    {
        if (_iceServer?.ServerEndPoint == null)
        {
            logger.LogWarning("There is no TURN server to send a Create Permission request to.");
            return SocketError.NotConnected;
        }

        _peers[TurnClientAllocation.Normalise(remoteEndPoint.Address)] = remoteEndPoint;

        return _iceServer.Allocation.RequestPermission(remoteEndPoint);
    }

    /// <summary>Whether an end point is the TURN server's.</summary>
    internal bool IsServer(IPEndPoint endPoint) => RTPChannel.IsSameEndPoint(endPoint, _iceServer?.ServerEndPoint);

    /// <summary>
    /// Sends data to a peer through the relay: in ChannelData once a channel is bound to it, until then in a Send
    /// indication. The channel is for the peer RTP goes to.
    /// </summary>
    internal SocketError SendTo(IPEndPoint peer, byte[] data)
    {
        // The one channel is for RTP. RTCP that isn't multiplexed goes to another port, and would take it each time.
        bool isRtcp = data.Length > 1 && RTCPReportTypes.IsDefined(data[1]);

        if (!isRtcp && !RTPChannel.IsSameEndPoint(peer, _mediaPeer))
        {
            _mediaPeer = peer;
        }

        return _iceServer.Allocation.SendTo(peer, data, true);
    }

    /// <summary>
    /// Takes the data out of TURN ChannelData (RFC 8656 Section 12.6). Only a channel this end bound is accepted,
    /// and only from the TURN server: ChannelData says which peer data came from by its channel number alone.
    /// </summary>
    /// <param name="remoteEndPoint">Where it came from. Set to the peer the data came from.</param>
    /// <param name="packet">The ChannelData. Set to the data in it.</param>
    /// <returns>False if it's to be dropped.</returns>
    internal bool TryUnwrapChannelData(ref IPEndPoint remoteEndPoint, ref byte[] packet)
    {
        if (!IsServer(remoteEndPoint) ||
            !TurnChannelData.TryParse(packet, out var channelNumber, out var data) ||
            data.Length < RTPHeader.MIN_HEADER_LEN ||
            _iceServer.Allocation.GetChannelPeer(channelNumber) is not { } peer)
        {
            logger.LogDebug("TURN client dropped ChannelData from {RemoteEndPoint}: it wasn't from the TURN server, was too short, or its channel isn't bound.", remoteEndPoint);
            return false;
        }

        remoteEndPoint = peer;
        packet = data;
        return true;
    }

    /// <summary>
    /// Handles the TURN server's responses.
    /// </summary>
    private void GotStunMessage(STUNMessage message, IPEndPoint remoteEndPoint, bool wasRelayed)
    {
        // No response to a request of ours comes from a peer through the relay.
        if (wasRelayed || _iceServer == null)
        {
            return;
        }

        switch (message.Header.MessageType)
        {
            case STUNMessageTypesEnum.CreatePermissionSuccessResponse:
            case STUNMessageTypesEnum.CreatePermissionErrorResponse:
            case STUNMessageTypesEnum.ChannelBindSuccessResponse:
            case STUNMessageTypesEnum.ChannelBindErrorResponse:
                _iceServer.Allocation.GotPeerResponse(message, remoteEndPoint);
                break;
            default:
                _iceServer.GotStunResponse(message, remoteEndPoint);
                break;
        }
    }

    private void StartKeepAlive()
    {
        lock (_timerLock)
        {
            if (_keepAliveTimer == null && _rtpChannel?.IsClosed == false)
            {
                _hasGivenUpRefreshing = false;
                _keepAliveTimer = new Timer(_ => KeepAlive(), null, KEEP_ALIVE_PERIOD_MILLISECONDS, KEEP_ALIVE_PERIOD_MILLISECONDS);
            }
        }
    }

    private void StopKeepAlive()
    {
        lock (_timerLock)
        {
            _keepAliveTimer?.Dispose();
            _keepAliveTimer = null;
        }
    }

    /// <summary>
    /// Refreshes the allocation, its permissions and its channel when they're due to be, and sends again the
    /// requests that haven't been answered.
    /// </summary>
    private void KeepAlive()
    {
        try
        {
            var allocation = _iceServer.Allocation;

            if (allocation.RelayEndPoint == null)
            {
                return;
            }

            if (Interlocked.Increment(ref _ticks) % ALLOCATION_REFRESH_TICKS == 0)
            {
                RefreshAllocation(allocation);
            }

            allocation.SendDueRequests();

            foreach (var peer in _peers)
            {
                allocation.Reach(peer.Value);
            }

            var mediaPeer = _mediaPeer;
            if (mediaPeer != null)
            {
                allocation.KeepPeer(mediaPeer);
            }
        }
        catch (Exception excp)
        {
            // An exception in a timer's callback would end the process.
            logger.LogError(excp, "Exception refreshing the TURN allocation. {ErrorMessage}", excp.Message);
        }
    }

    /// <summary>
    /// Refreshes the allocation, unless the server keeps refusing to: it's gone, and the remote party has been given
    /// its address, so another would be no use to the call.
    /// </summary>
    private void RefreshAllocation(TurnClientAllocation allocation)
    {
        if (_iceServer.ErrorResponseCount < IceServer.MAX_ERRORS)
        {
            allocation.RefreshIfDue();
        }
        else if (!_hasGivenUpRefreshing)
        {
            _hasGivenUpRefreshing = true;
            logger.LogWarning("TURN server {Uri} refused to refresh the allocation {ErrorResponseCount} times, giving up on it.", _iceServer.Uri, _iceServer.ErrorResponseCount);
        }
    }

    private void OnClosed(string closeReason)
    {
        if (_rtpChannel != null)
        {
            Detach(_rtpChannel);
        }
    }

    private void Detach(RTPChannel rtpChannel)
    {
        StopKeepAlive();
        rtpChannel.OnStunMessageReceived -= GotStunMessage;
        rtpChannel.OnClosed -= OnClosed;

        if (rtpChannel.TurnClient == this)
        {
            rtpChannel.TurnClient = null;
        }
    }

    SocketError ITurnAllocationHost.SendToServer(IceServer server, STUNMessage request)
    {
        var rtpChannel = _rtpChannel;

        if (rtpChannel == null || rtpChannel.IsClosed)
        {
            logger.LogWarning("RTP channel is not set or closed, cannot send a TURN {MessageType} request.", request.Header.MessageType);
            return SocketError.NotConnected;
        }

        var sendResult = rtpChannel.Send(RTPChannelSocketsEnum.RTP, server.ServerEndPoint, server.GetAuthenticatedStunRequest(request));

        if (sendResult != SocketError.Success)
        {
            logger.LogWarning("Error sending {MessageType} request to TURN server {Uri} at {ServerEndPoint}. {SendResult}.",
                request.Header.MessageType, server._uri, server.ServerEndPoint, sendResult);
        }
        else
        {
            OnStunMessageSent?.Invoke(request, server.ServerEndPoint, false);
        }

        return sendResult;
    }

    SocketError ITurnAllocationHost.SendRelayed(IceServer server, byte[] message, bool isMedia, STUNMessage indication)
    {
        var sendResult = _rtpChannel.Send(RTPChannelSocketsEnum.RTP, server.ServerEndPoint, message);

        if (sendResult != SocketError.Success)
        {
            logger.LogWarning("Error sending TURN relay request to TURN server at {ServerEndPoint}. {SendResult}.", server.ServerEndPoint, sendResult);
        }

        return sendResult;
    }

    bool ITurnAllocationHost.TryTakeChannelNumber(TurnClientAllocation allocation, out ushort channelNumber)
    {
        int number = Interlocked.Increment(ref _lastChannelNumber);
        channelNumber = (ushort)number;
        return number <= TurnChannelData.MAX_CHANNEL_NUMBER;
    }

    void ITurnAllocationHost.RelayPeerStateChanged(TurnClientAllocation allocation, IPAddress peer, RelayPeerStatus status)
    {
        if (status.State == RelayPeerState.Ready)
        {
            logger.LogInformation("TURN server {Uri} will relay data to and from peer {Peer}.", allocation.Server.Uri, peer);
        }
    }
}
