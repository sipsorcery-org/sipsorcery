//-----------------------------------------------------------------------------
// Filename: IceGatherer.cs
//
// Description: Gathers the local ICE candidates of an RTP ICE channel: its host
// candidates, and the server reflexive and relay ones its STUN and TURN servers
// give (RFC 8445 Section 5.1.1).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 01 Jan 2027  Aaron Clauson   Created, from RtpIceChannel.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

/// <summary>
/// Gathers an RTP ICE channel's local candidates, and again for each ICE restart: the host candidates, and
/// from its STUN and TURN servers the server reflexive and relay ones. Gathering is complete once each
/// server has given its candidates or been given up on.
/// </summary>
/// <remarks>
/// The channel has the timer that calls <see cref="CheckServers"/>, sends the requests, and passes on the
/// servers' responses, which come on the receiving threads. No event or callback is called with
/// <see cref="_candidatesLock"/> held.
/// </remarks>
internal sealed class IceGatherer
{
    private static readonly ILogger logger = LogFactory.CreateLogger<IceGatherer>();

    private readonly List<RTCIceServer> _iceServers;
    private readonly RTCIceTransportPolicy _policy;
    private readonly IPAddress _bindAddress;
    private readonly bool _includeAllInterfaceAddresses;
    private readonly IceServerConnections _connections;
    private readonly ITurnAllocationHost _turnHost;
    private readonly Func<RTCIceCandidate, Task> _pairRelayCandidate;

    // The channel's clock.
    private readonly Func<DateTime> _clock;

    /// <summary>Held to check the servers, and by a restart, which waits for a check to finish.</summary>
    private readonly object _checksLock = new object();

    private ConcurrentBag<RTCIceCandidate> _candidates = new ConcurrentBag<RTCIceCandidate>();

    /// <summary>The STUN and TURN servers, by URI.</summary>
    public IceServerResolver Resolver { get; } = new IceServerResolver();

    public RTCIceGatheringState State { get; private set; } = RTCIceGatheringState.@new;

    /// <summary>The local username fragment of the ICE generation being gathered for.</summary>
    public string UsernameFragment { get; set; }

    /// <summary>A copy of the candidates gathered so far for this ICE generation.</summary>
    public List<RTCIceCandidate> Candidates => _candidates.ToList();

    /// <summary>
    /// The relay candidates to use in the checklist, one for each TURN server that has answered
    /// its Allocate. Every TURN server is used at once, so there may be one reached over UDP and
    /// one over TCP, and the checks decide between them (the UDP one has the higher priority).
    /// Replaced, never changed in place, so it can be read without a lock.
    /// </summary>
    public RTCIceCandidate[] RelayCandidates
    {
        get => _relayCandidates;
        internal set => _relayCandidates = value;
    }

    private volatile RTCIceCandidate[] _relayCandidates = new RTCIceCandidate[0];

    /// <summary>
    /// Guards adding the candidates from the ICE servers, which answer on their own threads: a
    /// relay candidate per TURN server, and a server reflexive candidate per address.
    /// </summary>
    private readonly object _candidatesLock = new object();

    /// <summary>Raised with each candidate as it's gathered.</summary>
    public event Action<RTCIceCandidate> OnCandidate;

    public event Action<RTCIceGatheringState> OnStateChange;

    /// <param name="iceServers">The channel's STUN and TURN servers, or null for none.</param>
    /// <param name="policy">Which candidates can be used.</param>
    /// <param name="bindAddress">The address the channel was asked to bind to, or null for any.</param>
    /// <param name="includeAllInterfaceAddresses">Whether there are host candidates for the addresses of every
    /// interface, or only the one the routing table gives.</param>
    /// <param name="connections">The TCP and TLS connections to the servers.</param>
    /// <param name="turnHost">What sends the requests to the servers, and for the TURN allocations.</param>
    /// <param name="pairRelayCandidate">Pairs a relay candidate just gathered with the remote candidates.</param>
    /// <param name="clock">The channel's clock, UTC.</param>
    public IceGatherer(
        List<RTCIceServer> iceServers,
        RTCIceTransportPolicy policy,
        IPAddress bindAddress,
        bool includeAllInterfaceAddresses,
        IceServerConnections connections,
        ITurnAllocationHost turnHost,
        Func<RTCIceCandidate, Task> pairRelayCandidate,
        Func<DateTime> clock)
    {
        _iceServers = iceServers;
        _policy = policy;
        _bindAddress = bindAddress;
        _includeAllInterfaceAddresses = includeAllInterfaceAddresses;
        _connections = connections;
        _turnHost = turnHost;
        _pairRelayCandidate = pairRelayCandidate;
        _clock = clock;

        Resolver.Clock = clock;
        Resolver.TurnHost = turnHost;

        if (_iceServers != null && _iceServers.Count > 0)
        {
            Resolver.InitialiseIceServers(_iceServers, _policy);
        }
    }

    /// <summary>
    /// Starts gathering. The host candidates are gathered before it returns. Without servers that completes it.
    /// </summary>
    /// <param name="rtpSocket">The socket the host candidates are for.</param>
    /// <returns>True if there are servers to gather from, with <see cref="CheckServers"/>.</returns>
    public bool Start(Socket rtpSocket)
    {
        State = RTCIceGatheringState.gathering;
        OnStateChange?.Invoke(State);

        if (_policy == RTCIceTransportPolicy.all)
        {
            _candidates = [.. GetHostCandidates(rtpSocket)];

            logger.LogDebug("RTP ICE Channel discovered {CandidateCount} local candidates.", _candidates.Count);
        }
        else if (_policy == RTCIceTransportPolicy.relay)
        {
            logger.LogDebug("RTP ICE Channel is using a relay only policy, no local candidates will be gathered.");
        }

        if (Resolver.IceServers.Count > 0)
        {
            return true;
        }

        State = RTCIceGatheringState.complete;
        OnStateChange?.Invoke(State);
        return false;
    }

    /// <summary>
    /// Readies the gatherer to start again, for an ICE restart.
    /// </summary>
    public void Restart()
    {
        _candidates = new ConcurrentBag<RTCIceCandidate>();
        RestartServers();
        State = RTCIceGatheringState.@new;
    }

    /// <summary>
    /// Readies the ICE servers to gather the server reflexive and relay candidates of an ICE restart.
    /// The relay candidate from before is the earlier ICE generation's, so the restart's checklist
    /// doesn't pair it, and the restart's is gathered (RFC 8445 Section 9).
    /// </summary>
    /// <remarks>
    /// A TURN allocation is kept, as the pair in use may be relayed by it until the restart nominates
    /// another, and as the server would refuse another Allocate from the same 5-tuple with a 437
    /// (RFC 8656 Section 7.2). A Refresh confirms the server still has it, and its relay and server
    /// reflexive addresses are then the restart's candidates too (RFC 8445 Section 9 and RFC 8839
    /// Section 4.4.1.1.1 allow a restart to reuse candidates). A 437 answer says the server no longer
    /// has it (RFC 8656 Section 8.3), as when it has expired, the server has restarted, or this end's
    /// address has changed, and a new one is allocated. A TURN server whose Allocate is still to be
    /// answered is kept too, and goes on with it, as the allocation it makes would refuse a new one.
    /// Every TURN server is used at once, so each one that hasn't failed is kept like this, unless it's
    /// reached over TCP or TLS and the connection has been lost: the allocation belongs to that
    /// connection's 5-tuple (RFC 8656 Section 3.2). The other ICE servers
    /// start afresh: a STUN server's binding is done again, and a server that failed before is tried again,
    /// over a new connection if it's reached over TCP or TLS.
    /// </remarks>
    private void RestartServers()
    {
        // Waits for a CheckServers the disposed timer may still be running.
        lock (_checksLock)
        {
            var turnServers = Resolver.IceServers.Values
                .Where(x => x.Error == SocketError.Success && x.IsTurn &&
                    (x.Protocol != ProtocolType.Tcp || _connections.IsUsable(x._uri)))
                .ToList();

            // Before the connections are renewed, so that what's still sent through these can't go to
            // the new ones.
            foreach (var replaced in Resolver.IceServers.Values.Except(turnServers))
            {
                replaced.IsReplaced = true;
            }

            lock (_candidatesLock)
            {
                RelayCandidates = new RTCIceCandidate[0];
            }

            Resolver.InitialiseIceServers(_iceServers, _policy, turnServers);
            _connections.Restart(turnServers);

            foreach (var turnServer in turnServers)
            {
                turnServer.Gathered = false;

                if (turnServer.RelayEndPoint != null)
                {
                    turnServer.Allocation.StartConfirming();
                }
                else
                {
                    turnServer.RestartRequest();
                }
            }
        }
    }

    /// <summary>
    /// Acquires an ICE candidate for each IP address that this host has except for:
    /// - Loopback addresses must not be included.
    /// - Deprecated IPv4-compatible IPv6 addresses and IPv6 site-local unicast addresses
    ///   must not be included,
    /// - IPv4-mapped IPv6 address should not be included.
    /// - If a non-location tracking IPv6 address is available use it and do not included 
    ///   location tracking enabled IPv6 addresses (i.e. prefer temporary IPv6 addresses over 
    ///   permanent addresses), see RFC6724.
    ///
    /// SECURITY NOTE: https://tools.ietf.org/html/draft-ietf-rtcweb-ip-handling-12#section-5.2
    /// Makes recommendations about how host IP address information should be exposed.
    /// Of particular relevance are:
    /// 
    ///   Mode 1:  Enumerate all addresses: WebRTC MUST use all network
    ///   interfaces to attempt communication with STUN servers, TURN
    ///   servers, or peers.This will converge on the best media
    ///   path, and is ideal when media performance is the highest
    ///   priority, but it discloses the most information.
    ///    
    ///   Mode 2:  Default route + associated local addresses: WebRTC MUST
    ///   follow the kernel routing table rules, which will typically
    ///   cause media packets to take the same route as the
    ///   application's HTTP traffic.  If an enterprise TURN server is
    ///   present, the preferred route MUST be through this TURN
    ///   server.Once an interface has been chosen, the private IPv4
    ///   and IPv6 addresses associated with this interface MUST be
    ///   discovered and provided to the application as host
    ///   candidates.This ensures that direct connections can still
    ///   be established in this mode.
    ///   
    /// This implementation implements Mode 2.
    /// </summary>
    /// <remarks>
    /// See https://tools.ietf.org/html/rfc8445#section-5.1.1.1
    /// See https://tools.ietf.org/html/rfc6874 for a recommendation on how scope or zone ID's
    /// should be represented as strings in IPv6 link local addresses. Due to parsing
    /// issues in at least two other WebRTC stacks (as of Feb 2021) any zone ID is removed
    /// from an ICE candidate string.
    /// </remarks>
    /// <param name="rtpSocket">The socket the candidates are for.</param>
    /// <returns>A list of "host" ICE candidates for the local machine.</returns>
    private List<RTCIceCandidate> GetHostCandidates(Socket rtpSocket)
    {
        List<RTCIceCandidate> hostCandidates = new List<RTCIceCandidate>();
        RTCIceCandidateInit init = new RTCIceCandidateInit { usernameFragment = UsernameFragment };

        var localEndPoint = (IPEndPoint)rtpSocket.LocalEndPoint;
        var rtpBindAddress = localEndPoint.Address;

        // We get a list of local addresses that can be used with the address the RTP socket is bound on.
        List<IPAddress> localAddresses = null;
        if (IPAddress.IPv6Any.Equals(rtpBindAddress))
        {
            if (rtpSocket.DualMode)
            {
                // IPv6 dual mode listening on [::] means we can use all valid local addresses.
                localAddresses = NetServices.GetLocalAddressesOnInterface(_bindAddress, _includeAllInterfaceAddresses)
                    .Where(x => !IPAddress.IsLoopback(x) && !x.IsIPv4MappedToIPv6 && !x.IsIPv6SiteLocal && !x.IsIPv6LinkLocal).ToList();
            }
            else
            {
                // IPv6 but not dual mode on [::] means can use all valid local IPv6 addresses.
                localAddresses = NetServices.GetLocalAddressesOnInterface(_bindAddress, _includeAllInterfaceAddresses)
                    .Where(x => x.AddressFamily == AddressFamily.InterNetworkV6
                    && !IPAddress.IsLoopback(x) && !x.IsIPv4MappedToIPv6 && !x.IsIPv6SiteLocal && !x.IsIPv6LinkLocal).ToList();
            }
        }
        else if (IPAddress.Any.Equals(rtpBindAddress))
        {
            // IPv4 on 0.0.0.0 means can use all valid local IPv4 addresses.
            localAddresses = NetServices.GetLocalAddressesOnInterface(_bindAddress, _includeAllInterfaceAddresses)
                .Where(x => x.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(x)).ToList();
        }
        else
        {
            // If not bound on a [::] or 0.0.0.0 means we're only listening on a specific IP address
            // and that's the only one that can be used for the host candidate.
            localAddresses = new List<IPAddress> { rtpBindAddress };
        }

        foreach (var localAddress in localAddresses)
        {
            var hostCandidate = new RTCIceCandidate(init);
            hostCandidate.SetAddressProperties(RTCIceProtocol.udp, localAddress, (ushort)localEndPoint.Port, RTCIceCandidateType.host, null, 0);

            // We currently only support a single multiplexed connection for all data streams and RTCP.
            if (hostCandidate.component == RTCIceComponent.rtp && hostCandidate.sdpMLineIndex == RtpIceChannel.SDP_MLINE_INDEX)
            {
                hostCandidates.Add(hostCandidate);

                OnCandidate?.Invoke(hostCandidate);
            }
        }

        return hostCandidates;
    }

    /// <summary>
    /// Checks the servers, sending the STUN binding and TURN Allocate requests that are due. Called from a
    /// timer until gathering completes. Every ICE server is used at once, as RFC 8445 Section
    /// 5.1.1.2 has it: with TURN servers reached over UDP and over TCP, both relay candidates are
    /// gathered, the checks decide between them, and the UDP one, whose priority is higher, is
    /// preferred when both work. Gathering completes when each server has given its candidates or
    /// failed, if every one has failed with whatever host candidates there are.
    /// </summary>
    public void CheckServers()
    {
        // The lock is to ensure the timer callback doesn't run multiple instances in parallel.
        if (Monitor.TryEnter(_checksLock))
        {
            try
            {
                foreach (var iceServer in Resolver.IceServers.Values)
                {
                    if (iceServer.Error == SocketError.Success && !iceServer.Gathered)
                    {
                        CheckServer(iceServer);
                    }
                }

                CompleteIfDone();
            }
            finally
            {
                Monitor.Exit(_checksLock);
            }
        }
    }

    /// <summary>
    /// Runs the state machine of one ICE server, still gathering: it sends the request due, or
    /// fails the server if it can't be reached or refuses the credentials.
    /// </summary>
    private void CheckServer(IceServer iceServer)
    {
        if (!iceServer.Allocation.Confirming &&
            ((iceServer.IsTurn && iceServer.RelayEndPoint != null) ||
            (!iceServer.IsTurn && iceServer.ServerReflexiveEndPoint != null)))
        {
            // Successfully set up the ICE server; its candidates are being added. Do nothing.
        }
        // If the ICE server hasn't yet been resolved skip and retry again when the next ICE server check runs.
        else if (iceServer.ServerEndPoint == null &&
            _clock().Subtract(iceServer.DnsLookupSentAt).TotalSeconds < IceServer.DNS_LOOKUP_TIMEOUT_SECONDS)
        {
            // Do nothing.
        }
        // DNS lookup for ICE server host has timed out.
        else if (iceServer.ServerEndPoint == null)
        {
            logger.LogWarning("ICE server DNS resolution failed for {Uri}.", iceServer._uri);
            iceServer.Error = SocketError.TimedOut;
        }
        // The connection to a server reached over TCP or TLS is still being made, with the first request
        // waiting for it. The time the request has to be answered in starts once it's made.
        else if (iceServer.Protocol == ProtocolType.Tcp && _connections.IsConnecting(iceServer._uri, out bool timedOut))
        {
            if (timedOut)
            {
                logger.LogWarning("Connecting to ICE server {Uri} timed out.", iceServer._uri);
                iceServer.Error = SocketError.TimedOut;
            }
            else
            {
                iceServer.RequestStartedAt = _clock();
            }
        }
        // The connection couldn't be made.
        else if (iceServer.Protocol == ProtocolType.Tcp && _connections.TryTakeFailure(iceServer._uri, out var connectError))
        {
            iceServer.Error = connectError;
        }
        // The connection was made and has since been lost, and with it any request sent on it, which isn't
        // sent again.
        else if (iceServer.Protocol == ProtocolType.Tcp && !_connections.IsUsable(iceServer._uri))
        {
            logger.LogWarning("The connection to ICE server {Uri} was lost.", iceServer._uri);
            iceServer.Error = SocketError.NotConnected;
        }
        // The server hasn't answered the request in the time gathering gives it. Each request has its own,
        // as a server that has answered, such as with a 401 asking for credentials, can still go quiet.
        else if (iceServer.HasRequestTimedOut(IceServer.GATHERING_TIMEOUT_MILLISECONDS))
        {
            logger.LogWarning("Connection attempt to ICE server {Uri} timed out after {RequestsSent} requests.", iceServer._uri, iceServer.OutstandingRequestsSent);
            iceServer.Error = SocketError.TimedOut;
        }
        // Maximum number of error response have been received for the requests sent to this ICE server.
        else if (iceServer.ErrorResponseCount >= IceServer.MAX_ERRORS)
        {
            logger.LogWarning("Connection attempt to ICE server {Uri} cancelled after {ErrorResponseCount} error responses.", iceServer._uri, iceServer.ErrorResponseCount);
            iceServer.Error = SocketError.AccessDenied;
        }
        // The request sent may still be answered, and isn't due to be sent again.
        else if (!iceServer.IsRequestDue())
        {
            // Do nothing.
        }
        // Confirm the TURN allocation an ICE restart keeps.
        else if (iceServer.Allocation.Confirming)
        {
            logger.LogDebug("Sending TURN refresh request to ICE server {Uri} to confirm its allocation for an ICE restart.", iceServer._uri);
            iceServer.Error = iceServer.Allocation.SendRefresh();
        }
        // Send STUN binding request.
        else if (iceServer.ServerReflexiveEndPoint == null && !iceServer.IsTurn)
        {
            logger.LogDebug("Sending STUN binding request to ICE server {Uri} with address {EndPoint}.", iceServer._uri, iceServer.ServerEndPoint);
            iceServer.Error = SendStunBindingRequest(iceServer);
        }
        // Send TURN binding request.
        else if (iceServer.ServerReflexiveEndPoint == null && iceServer.IsTurn)
        {
            logger.LogDebug("Sending TURN allocate request to ICE server {Uri} with address {EndPoint}.", iceServer._uri, iceServer.ServerEndPoint);
            iceServer.Error = iceServer.Allocation.SendAllocate();
        }
        else
        {
            logger.LogWarning("The ICE server reached an unexpected state {Uri}.", iceServer._uri);
        }
    }

    /// <summary>
    /// Completes gathering once every ICE server has given its candidates or failed.
    /// </summary>
    private void CompleteIfDone()
    {
        if (State != RTCIceGatheringState.gathering ||
            !Resolver.IceServers.Values.All(x => x.Gathered || x.Error != SocketError.Success))
        {
            return;
        }

        lock (_candidatesLock)
        {
            if (State != RTCIceGatheringState.gathering)
            {
                return;
            }

            State = RTCIceGatheringState.complete;
        }

        OnStateChange?.Invoke(RTCIceGatheringState.complete);
    }

    /// <summary>
    /// Adds candidates and updates the checklist for an ICE server that has completed
    /// the initial connectivity checks.
    /// </summary>
    /// <param name="iceServer">The ICE server that the initial checks have been completed
    /// for.</param>
    private async Task AddServerCandidates(IceServer iceServer)
    {
        RTCIceCandidateInit init = new RTCIceCandidateInit
        {
            usernameFragment = UsernameFragment,
            sdpMid = RtpIceChannel.SDP_MID,
            sdpMLineIndex = RtpIceChannel.SDP_MLINE_INDEX,
        };

        // Done with until an ICE restart, so its checks stop.
        iceServer.Gathered = true;

        // Only from a server reached over UDP: one learnt over TCP or TLS is the NAT's mapping for
        // that connection, of no use to UDP media. One already gathered from another server is
        // redundant (RFC 8445 Section 5.1.3).
        RTCIceCandidate svrRflxCandidate = null;
        if (_policy == RTCIceTransportPolicy.all && iceServer.ServerReflexiveEndPoint != null && iceServer.IsUdp)
        {
            lock (_candidatesLock)
            {
                var srflxEndPoint = iceServer.ServerReflexiveEndPoint;
                if (!_candidates.Any(x => x.type == RTCIceCandidateType.srflx && x.usernameFragment == UsernameFragment &&
                    x.address == srflxEndPoint.Address.ToString() && x.port == srflxEndPoint.Port))
                {
                    svrRflxCandidate = iceServer.GetCandidate(init, RTCIceCandidateType.srflx);
                    if (svrRflxCandidate != null)
                    {
                        _candidates.Add(svrRflxCandidate);
                    }
                }
            }
        }

        if (svrRflxCandidate != null)
        {
            logger.LogDebug("Adding server reflex ICE candidate for ICE server {Uri} and {EndPoint}.", iceServer._uri, iceServer.ServerReflexiveEndPoint);

            // Note server reflexive candidates don't update the checklist pairs since it's merely an
            // alternative way to represent an existing host candidate.
            OnCandidate?.Invoke(svrRflxCandidate);
        }

        if (iceServer.RelayEndPoint != null)
        {
            RTCIceCandidate relayCandidate = iceServer.GetCandidate(init, RTCIceCandidateType.relay);
            bool added = false;

            if (relayCandidate != null)
            {
                relayCandidate.SetDestinationEndPoint(iceServer.RelayEndPoint);

                // A local relay candidate is stored so it can be paired with any remote candidates
                // that arrive after the checklist update carried out in this method. One per server.
                lock (_candidatesLock)
                {
                    var relayCandidates = RelayCandidates;
                    if (!relayCandidates.Any(x => x.IceServer == iceServer))
                    {
                        RelayCandidates = relayCandidates.Concat(new[] { relayCandidate }).ToArray();
                        _candidates.Add(relayCandidate);
                        added = true;
                    }
                }
            }

            if (added)
            {
                logger.LogDebug("Adding relay ICE candidate for ICE server {Uri} and {EndPoint}.", iceServer._uri, iceServer.RelayEndPoint);
                OnCandidate?.Invoke(relayCandidate);

                await _pairRelayCandidate(relayCandidate).ConfigureAwait(false);
            }
        }

        CompleteIfDone();
    }

    /// <summary>
    /// The server a STUN response answers a request to, by its transaction ID, or null if it's none of them.
    /// </summary>
    public IceServer FindServer(byte[] transactionID)
    {
        var servers = Resolver.IceServers;
        if (servers.Count == 0)
        {
            return null;
        }

        string txID = Encoding.ASCII.GetString(transactionID);

        foreach (var server in servers)
        {
            if (server.Value.IsTransactionIDMatch(txID))
            {
                return server.Value;
            }
        }

        return null;
    }

    /// <summary>
    /// Acts on a server's response to a Binding, Allocate or Refresh request, adding the candidates it gives.
    /// </summary>
    public async Task GotResponse(IceServer iceServer, STUNMessage response, IPEndPoint remoteEndPoint)
    {
        if (iceServer.GotStunResponse(response, remoteEndPoint))
        {
            // Safe to wait here as the candidates from an ICE server will always be IP addresses only,
            // no DNS lookups required.
            await AddServerCandidates(iceServer).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The relay candidate of this ICE generation from a TURN server, or null if it has none yet.
    /// </summary>
    public RTCIceCandidate GetRelayCandidate(IceServer relayServer) =>
        relayServer == null ? null : RelayCandidates.FirstOrDefault(x => x.IceServer == relayServer);

    /// <summary>
    /// Sends a STUN binding request to an ICE server.
    /// </summary>
    /// <param name="iceServer">The ICE server to send the request to.</param>
    /// <returns>The result of the send attempt. Note this is the return code from the
    /// socket send call and not the result code from the STUN response.</returns>
    private SocketError SendStunBindingRequest(IceServer iceServer)
    {
        iceServer.RequestSent();

        // Send a STUN binding request.
        STUNMessage stunRequest = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
        stunRequest.Header.TransactionId = Encoding.ASCII.GetBytes(iceServer.TransactionID);

        return _turnHost.SendToServer(iceServer, stunRequest);
    }
}
