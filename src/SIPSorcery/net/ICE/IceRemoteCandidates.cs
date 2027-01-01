//-----------------------------------------------------------------------------
// Filename: IceRemoteCandidates.cs
//
// Description: The remote peer's ICE candidates and credentials for an RTP ICE
// channel: which candidates can be used, which ICE generation they belong to, the
// resolution of their host names, and the end points they make known.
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
using System.Threading;
using System.Threading.Tasks;
using DnsClient;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

/// <summary>
/// The remote peer's ICE candidates and credentials, for the current ICE generation and the ones before a
/// restart.
/// </summary>
/// <remarks>
/// The channel pairs the candidates: it takes them with <see cref="TryTakePending"/> and has their host names
/// resolved with <see cref="ResolveAsync"/>. It can hold its checklist lock when it calls this class, which
/// doesn't call out with <see cref="_lock"/> held.
/// </remarks>
internal sealed class IceRemoteCandidates
{
    private const string MDNS_TLD = ".local";           // Top Level Domain name for multicast lookups as per RFC6762.

    private static readonly ILogger logger = LogFactory.CreateLogger<IceRemoteCandidates>();

    private readonly RTCIceComponent _component;

    // Made when a host name first needs it, which is rarely.
    private readonly Lazy<LookupClient> _dnsClient;

    /// <summary>Guards the candidates, and rebuilding the end points known from them.</summary>
    private readonly object _lock = new object();

    /// <summary>Every candidate known, those from before an ICE restart too.</summary>
    private readonly List<RTCIceCandidate> _candidates = new List<RTCIceCandidate>();

    /// <summary>
    /// The candidates of the ICE generations before a restart: every one known when the restart's checklist
    /// starts. That checklist doesn't pair them (RFC 8445 Section 9), while <see cref="_candidates"/> keeps
    /// them for the source address filter, as media goes on over the pair in use until the restart nominates
    /// another. Compared by reference, RTCIceCandidate having no equality of its own.
    /// </summary>
    private readonly HashSet<RTCIceCandidate> _previousGeneration = new HashSet<RTCIceCandidate>();

    // Precomputed, normalised snapshot of the known candidates' end points, read by the per-packet
    // IsKnownEndPoint filter. The candidate set is read-heavy (per packet) and write-rare (only during ICE
    // negotiation), so the IPv4-mapped IPv6 normalisation is done once here whenever the set or a candidate's
    // resolved end point changes; the hot path is then a lock-free hash lookup. The set is immutable once
    // published and rebuilt under the lock.
    private volatile HashSet<IPEndPoint> _knownEndPoints = new HashSet<IPEndPoint>();

    /// <summary>
    /// The candidates waiting to be processed to determine if they will create a new checklist entry.
    /// </summary>
    private readonly ConcurrentQueue<RTCIceCandidate> _pending = new ConcurrentQueue<RTCIceCandidate>();

    /// <summary>
    /// The candidates being paired, which can wait on an mDNS or DNS lookup. The checklist isn't failed while
    /// any are (RFC 8838 Section 8).
    /// </summary>
    private int _beingPaired;

    /// <summary>
    /// The remote username fragments from before an ICE restart.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _previousUsernameFragments = new ConcurrentDictionary<string, bool>();

    private volatile bool _isAwaitingRestartCredentials;
    private volatile bool _endOfCandidates;

    /// <summary>Raised with a candidate that can't be used, and why.</summary>
    public event Action<RTCIceCandidate, string> OnCandidateError;

    /// <param name="component">The ICE component candidates have to be for.</param>
    /// <param name="nameServers">The name servers for host names other than mDNS ones, or null for the
    /// system's.</param>
    public IceRemoteCandidates(RTCIceComponent component, IEnumerable<NameServer> nameServers)
    {
        _component = component;

        // Copied now, so that changing the list later changes only the channels made after that. If the client
        // can't be made, with no network yet say, the next lookup tries again.
        var servers = nameServers?.ToArray();
        _dnsClient = new Lazy<LookupClient>(
            () => servers != null ? new LookupClient(servers) : new LookupClient(),
            LazyThreadSafetyMode.PublicationOnly);
    }

    /// <summary>The remote peer's username fragment, or null until it's known.</summary>
    public string UsernameFragment { get; private set; }

    public string Password { get; private set; }

    /// <summary>
    /// Set by <see cref="AwaitRestartCredentials"/> until the remote peer's credentials for the restart are set.
    /// Until then the remote credentials are the ones from before the restart, which the remote
    /// peer no longer accepts, and the new ones that replace them are part of this restart rather
    /// than one of the remote peer's.
    /// </summary>
    public bool IsAwaitingRestartCredentials => _isAwaitingRestartCredentials;

    /// <summary>
    /// Whether the remote peer has indicated end-of-candidates for the current ICE generation
    /// (RFC 8838 Section 14). An ICE restart clears it.
    /// </summary>
    public bool EndOfCandidates => _endOfCandidates;

    /// <summary>
    /// Whether the remote peer has no more candidates to give for the checklist: it has sent its
    /// end-of-candidates indication, and the ones it gave have all been paired, none waiting on an
    /// mDNS or DNS lookup. Until then a Trickle ICE agent keeps a checklist whose entries have all
    /// failed running (RFC 8838 Section 8).
    /// </summary>
    public bool IsComplete =>
        _endOfCandidates &&
        _pending.IsEmpty &&
        Volatile.Read(ref _beingPaired) == 0;

    /// <summary>A copy of every candidate known, those from before an ICE restart too.</summary>
    public List<RTCIceCandidate> GetAll()
    {
        lock (_lock)
        {
            return _candidates.ToList();
        }
    }

    /// <summary>
    /// The remote candidates of the current ICE generation, the ones the checklist may pair: all
    /// those known but the ones from before an ICE restart.
    /// </summary>
    public List<RTCIceCandidate> GetGeneration()
    {
        lock (_lock)
        {
            return _candidates.Where(x => !_previousGeneration.Contains(x)).ToList();
        }
    }

    /// <summary>Whether a candidate is from before an ICE restart.</summary>
    public bool IsPreviousGeneration(RTCIceCandidate candidate)
    {
        lock (_lock)
        {
            return _previousGeneration.Contains(candidate);
        }
    }

    /// <summary>
    /// Sets the remote peer's credentials.
    /// </summary>
    /// <returns>True if they're the remote peer restarting ICE, rather than its first ones or its answer to
    /// this end's restart.</returns>
    public bool SetCredentials(string usernameFragment, string password)
    {
        bool isChange = UsernameFragment != null &&
            (usernameFragment != UsernameFragment || password != Password);

        // After AwaitRestartCredentials the new credentials are this end's restart completing. Otherwise
        // new remote credentials are the remote peer restarting ICE (RFC 9429 Section 5.10).
        bool isRemoteRestart = isChange && !_isAwaitingRestartCredentials;
        _isAwaitingRestartCredentials = false;

        if (isChange && usernameFragment != UsernameFragment)
        {
            _previousUsernameFragments.TryAdd(UsernameFragment, true);
        }

        if (isChange)
        {
            // New remote credentials are a new ICE generation, with candidates of its own.
            _endOfCandidates = false;
        }

        UsernameFragment = usernameFragment;
        Password = password;

        return isRemoteRestart;
    }

    /// <summary>Records that this end has restarted ICE, so the remote peer's credentials are to change.</summary>
    public void AwaitRestartCredentials() => _isAwaitingRestartCredentials = true;

    /// <summary>
    /// Starts a new ICE generation, for a restart. The candidates known so far are from before it, so they
    /// aren't paired, and the ones still waiting to be are discarded, but they stay known to the source
    /// address filter. The remote peer's end-of-candidates indication is cleared.
    /// </summary>
    public void StartGeneration()
    {
        lock (_lock)
        {
            _previousGeneration.UnionWith(_candidates);
        }

        while (_pending.TryDequeue(out _)) { }

        _endOfCandidates = false;
    }

    /// <summary>
    /// Adds a candidate from the remote peer, to be paired if it can be used and isn't from before an ICE
    /// restart.
    /// </summary>
    public void Add(RTCIceCandidate candidate)
    {
        if (candidate == null || string.IsNullOrWhiteSpace(candidate.address))
        {
            // Note that the way ICE signals the end of the gathering stage is to send
            // an empty candidate or "end-of-candidates" SDP attribute.
            OnCandidateError?.Invoke(candidate, "Remote ICE candidate was empty.");
        }
        else if (candidate.component != _component)
        {
            // This occurs if the remote party made an offer and assumed we couldn't multiplex the audio and video streams.
            // It will offer the same ICE candidates separately for the audio and video announcements.
            OnCandidateError?.Invoke(candidate, "Remote ICE candidate has unsupported component.");
        }
        else if (candidate.sdpMLineIndex != 0)
        {
            // This implementation currently only supports audio and video multiplexed on a single channel.
            OnCandidateError?.Invoke(candidate, $"Remote ICE candidate only supports multiplexed media, excluding remote candidate with non-zero sdpMLineIndex of {candidate.sdpMLineIndex}.");
        }
        else if (candidate.protocol == RTCIceProtocol.tcp && candidate.tcpType == RTCIceTcpCandidateType.active)
        {
            // Active TCP candidates (RFC 6544) only make outbound connections and advertise the discard
            // port 9 as a placeholder, so there is never anything to connect to. Browsers, e.g. Chrome,
            // send these alongside their UDP candidates. Even with TCP support they could only be paired
            // with a local passive candidate.
            logger.LogDebug("RTP ICE Channel ignoring remote active TCP candidate {Candidate}.", candidate);
            OnCandidateError?.Invoke(candidate, $"Remote ICE candidate is an active TCP candidate, which has no listening port that can be connected to.");
        }
        else if (candidate.protocol != RTCIceProtocol.udp)
        {
            // This implementation currently only supports UDP for RTP communications.
            logger.LogDebug("RTP ICE Channel ignoring remote {Protocol} candidate {Candidate}.", candidate.protocol, candidate);
            OnCandidateError?.Invoke(candidate, $"Remote ICE candidate has an unsupported transport protocol {candidate.protocol}.");
        }
        else if (IPAddress.TryParse(candidate.address, out var addr) &&
            (IPAddress.Any.Equals(addr) || IPAddress.IPv6Any.Equals(addr)))
        {
            OnCandidateError?.Invoke(candidate, $"Remote ICE candidate had a wildcard IP address {candidate.address}.");
        }
        else if (candidate.port <= 0 || candidate.port > IPEndPoint.MaxPort)
        {
            OnCandidateError?.Invoke(candidate, $"Remote ICE candidate had an invalid port {candidate.port}.");
        }
        else if(IPAddress.TryParse(candidate.address, out var addrIPv6) &&
                addrIPv6.AddressFamily == AddressFamily.InterNetworkV6 &&
                !Socket.OSSupportsIPv6 &&
                NetServices.HasActiveIPv6Address())
        {
            OnCandidateError?.Invoke(candidate, $"Remote ICE candidate was for IPv6 but OS does not support {candidate.address}.");
        }
        else
        {
            // Have a remote candidate. Connectivity checks can start. Note because we support ICE trickle
            // we may also still be gathering candidates. Connectivity checks and gathering can be done in parallel.

            logger.LogDebug("RTP ICE Channel received remote candidate: {candidate}", candidate);

            bool isBeforeRestart = IsBeforeRestart(candidate.usernameFragment);

            lock (_lock)
            {
                _candidates.Add(candidate);

                if (isBeforeRestart)
                {
                    _previousGeneration.Add(candidate);
                }
                else
                {
                    _previousGeneration.Remove(candidate);
                }

                RefreshKnownEndPoints();
            }

            if (isBeforeRestart)
            {
                // A candidate of the remote peer's ICE generation from before a restart. It's kept
                // for the source address filter, but not paired (RFC 8445 Section 9).
                logger.LogDebug("RTP ICE Channel not pairing remote candidate {Candidate}, it's from before the ICE restart.", candidate.ToShortString());
            }
            else
            {
                _pending.Enqueue(candidate);
            }
        }
    }

    /// <summary>
    /// Adds a peer reflexive candidate, learnt from the remote peer's checks. The caller pairs it.
    /// </summary>
    public void AddPeerReflexive(RTCIceCandidate candidate)
    {
        lock (_lock)
        {
            _candidates.Add(candidate);
            RefreshKnownEndPoints();
        }
    }

    /// <summary>
    /// Takes the next candidate waiting to be paired.
    /// </summary>
    public bool TryTakePending(out RTCIceCandidate candidate) => _pending.TryDequeue(out candidate);

    /// <summary>
    /// Counts a candidate as being paired, until <see cref="EndPairing"/>.
    /// </summary>
    public void StartPairing() => Interlocked.Increment(ref _beingPaired);

    public void EndPairing() => Interlocked.Decrement(ref _beingPaired);

    /// <summary>
    /// Records the remote peer's end-of-candidates indication (RFC 8838 Section 14).
    /// </summary>
    /// <param name="usernameFragment">The username fragment the indication is for, null if it
    /// doesn't say. An indication for credentials other than the current remote ones is
    /// ignored: it is for an ICE generation still to come.</param>
    public void SetEndOfCandidates(string usernameFragment)
    {
        if (usernameFragment != null && UsernameFragment != null && usernameFragment != UsernameFragment)
        {
            logger.LogDebug("RTP ICE Channel end-of-candidates indication for username fragment {UsernameFragment} ignored, the remote one is {RemoteIceUser}.",
                usernameFragment, UsernameFragment);
            return;
        }

        if (!_endOfCandidates)
        {
            logger.LogDebug("RTP ICE Channel remote end-of-candidates indication received, later remote candidates will be ignored.");
            _endOfCandidates = true;
        }
    }

    /// <summary>
    /// Whether a remote username fragment is one the remote peer used before an ICE restart.
    /// </summary>
    public bool IsPreviousUsernameFragment(string usernameFragment) =>
        usernameFragment != null && usernameFragment != UsernameFragment &&
        _previousUsernameFragments.ContainsKey(usernameFragment);

    /// <summary>
    /// Whether a remote username fragment is from the remote peer's ICE generation before a restart:
    /// one it used before a restart, or, while a restart of this end waits for the remote peer's new
    /// credentials, the one still in use, which the restart is replacing.
    /// </summary>
    public bool IsBeforeRestart(string usernameFragment) =>
        IsPreviousUsernameFragment(usernameFragment) ||
        (_isAwaitingRestartCredentials && usernameFragment != null && usernameFragment == UsernameFragment);

    /// <summary>
    /// Whether an end point is the address and port of any candidate known, from before an ICE restart too.
    /// Called for each packet received.
    /// </summary>
    public bool IsKnownEndPoint(IPEndPoint endPoint) => _knownEndPoints.Contains(NormaliseIPv4Mapped(endPoint));

    public static IPEndPoint NormaliseIPv4Mapped(IPEndPoint endPoint) =>
        endPoint.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(endPoint.Address.MapToIPv4(), endPoint.Port) : endPoint;

    /// <summary>
    /// Rebuilds the snapshot <see cref="IsKnownEndPoint"/> reads. Called when a candidate is added or its end
    /// point is resolved (both rare). The caller holds <see cref="_lock"/>, which makes the rebuild and publish
    /// atomic, so a concurrent add cannot leave a stale snapshot.
    /// </summary>
    private void RefreshKnownEndPoints()
    {
        var endPoints = new HashSet<IPEndPoint>();

        foreach (var candidate in _candidates)
        {
            if (candidate.DestinationEndPoint != null)
            {
                endPoints.Add(NormaliseIPv4Mapped(candidate.DestinationEndPoint));
            }
        }

        _knownEndPoints = endPoints;
    }

    /// <summary>
    /// Sets a candidate's destination end point, looking up its address if that's a host name. If the lookup
    /// fails the end point is left as it was, null the first time.
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="mdnsResolver">The application's callback to resolve mDNS host names, or null to query for
    /// them.</param>
    public async Task ResolveAsync(RTCIceCandidate candidate, Func<string, Task<IPAddress[]>> mdnsResolver)
    {
        if (!IPAddress.TryParse(candidate.address, out var address))
        {
            if (candidate.address.EndsWith(MDNS_TLD, StringComparison.OrdinalIgnoreCase))
            {
                var addresses = await ResolveMdnsName(candidate, mdnsResolver).ConfigureAwait(false);
                if (addresses.Length == 0)
                {
                    logger.LogWarning("RTP ICE channel MDNS resolver failed to resolve {RemoteCandidateAddress}.", candidate.address);
                }
                else
                {
                    address = addresses[0];
                    logger.LogDebug("RTP ICE channel resolved MDNS hostname {RemoteCandidateAddress} to {RemoteCandidateIPAddr}.", candidate.address, address);
                }
            }
            else
            {
                // The candidate string can be a hostname or an IP address.
                var lookupResult = await _dnsClient.Value.QueryAsync(candidate.address, QueryType.A).ConfigureAwait(false);

                if (lookupResult.Answers.Count > 0)
                {
                    address = lookupResult.Answers.AddressRecords().FirstOrDefault()?.Address;
                    logger.LogWarning("RTP ICE channel resolved remote candidate {RemoteCandidateAddress} to {RemoteCandidateIPAddr}.", candidate.address, address);
                }
                else
                {
                    logger.LogDebug("RTP ICE channel failed to resolve remote candidate {RemoteCandidateAddress}.", candidate.address);
                }
            }
        }

        if (address != null)
        {
            candidate.SetDestinationEndPoint(new IPEndPoint(address, candidate.port));

            lock (_lock)
            {
                RefreshKnownEndPoints();
            }
        }
    }

    private async Task<IPAddress[]> ResolveMdnsName(RTCIceCandidate candidate, Func<string, Task<IPAddress[]>> mdnsResolver)
    {
        if (mdnsResolver != null)
        {
            return await mdnsResolver(candidate.address).ConfigureAwait(false);
        }

        // Default fallback: do an actual mDNS query via MdnsResolver.
        // Dns.GetHostAddressesAsync delegates to the OS resolver which on Windows
        // does not reliably handle .local lookups (depends on whether the OS-level
        // mDNS resolver is enabled, the multicast packet round-trips through the
        // firewall in time, etc.). Without a real mDNS query Chrome-published
        // .local candidates almost never resolve and ICE never gets to a
        // succeeded pair.
        IPAddress[] addresses;
        try
        {
            addresses = await MdnsResolver.ResolveAsync(candidate.address).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Error resolving mDNS hostname {Name}", candidate.address);
            return Array.Empty<IPAddress>();
        }

        if (addresses.Length == 0)
        {
            logger.LogWarning("RTP ICE channel mDNS resolver returned no answers for {CandidateAddress} within the timeout.", candidate.address);
            OnCandidateError?.Invoke(candidate, $"mDNS hostname {candidate.address} did not resolve within the query timeout.");
        }
        return addresses;
    }
}
