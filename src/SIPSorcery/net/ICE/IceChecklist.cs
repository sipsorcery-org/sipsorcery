//-----------------------------------------------------------------------------
// Filename: IceChecklist.cs
//
// Description: The candidate pairs an RTP ICE channel checks, and this end's ICE
// role, which their priorities depend on.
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
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

/// <summary>
/// The candidate pairs of the current ICE generation, in priority order, the pair in use, and this end's ICE
/// role. The checks on the pairs are <see cref="IceConnectivityChecks"/>'s.
/// </summary>
/// <remarks>
/// Nothing is sent and no event is raised with <see cref="_lock"/> held. It can be held when
/// <see cref="IceRemoteCandidates"/> takes its own lock, never the other way round.
/// </remarks>
internal sealed class IceChecklist
{
    /// <summary>The most pairs kept when remote candidates are paired: the lowest priority ones go.</summary>
    private const int MAX_ENTRIES = 25;

    private static readonly ILogger logger = LogFactory.CreateLogger<IceChecklist>();

    private readonly IceRemoteCandidates _remoteCandidates;
    private readonly Func<RTCIceCandidate, IPAddress, bool> _canReach;
    private readonly Func<Func<string, Task<IPAddress[]>>> _getMdnsResolver;

    // The channel's clock.
    private readonly Func<DateTime> _clock;

    /// <summary>Guards the pairs, and the role and tiebreaker when a role conflict changes them.</summary>
    private readonly object _lock = new object();

    private readonly List<ChecklistEntry> _entries = new List<ChecklistEntry>();

    private ulong _tiebreaker = Crypto.GetRandomULong();

    /// <param name="localCandidate">The local candidate of every pair that isn't relayed.</param>
    /// <param name="remoteCandidates">The remote candidates, which the pairs are made from.</param>
    /// <param name="canReach">Whether a local candidate can send to an address.</param>
    /// <param name="getMdnsResolver">Gets the application's callback to resolve mDNS host names, or null to
    /// query for them.</param>
    /// <param name="clock">The channel's clock, UTC.</param>
    public IceChecklist(
        RTCIceCandidate localCandidate,
        IceRemoteCandidates remoteCandidates,
        Func<RTCIceCandidate, IPAddress, bool> canReach,
        Func<Func<string, Task<IPAddress[]>>> getMdnsResolver,
        Func<DateTime> clock)
    {
        LocalCandidate = localCandidate;
        _remoteCandidates = remoteCandidates;
        _canReach = canReach;
        _getMdnsResolver = getMdnsResolver;
        _clock = clock;
    }

    /// <summary>
    /// For local candidates this implementation takes a shortcut to reduce complexity. 
    /// The RTP socket will always be bound to one of:
    ///  - IPAddress.IPv6Any [::], 
    ///  - IPAddress.Any 0.0.0.0, or,
    ///  - a specific single IP address. 
    /// As such it's only necessary to create a single checklist entry to cover all local
    /// Host type candidates.
    /// Host candidates must still be generated, based on all local IP addresses, and
    /// will need to be transmitted to the remote peer but they don't need to
    /// be used when populating the checklist.
    /// </summary>
    public RTCIceCandidate LocalCandidate { get; }

    /// <summary>The state of the checklist as the ICE checks are carried out.</summary>
    public ChecklistState State { get; private set; } = ChecklistState.Running;

    /// <summary>
    /// The pair in use, or null before one is nominated. A restart keeps the one from before it until it
    /// nominates another.
    /// </summary>
    public ChecklistEntry NominatedEntry { get; internal set; }

    /// <summary>
    /// Whether the checklist has still to nominate an entry: before ICE first connects, and
    /// during an ICE restart, when the nominated entry is the one from before the restart.
    /// </summary>
    public bool IsNominationPending => NominatedEntry == null || State != ChecklistState.Completed;

    /// <summary>True if this end has the controlling role, false for the controlled one.</summary>
    public bool IsController { get; set; }

    /// <summary>
    /// The tiebreaker this agent claims its role with, sent in the ICE-CONTROLLING or ICE-CONTROLLED
    /// attribute of its checks (RFC 8445 Section 16.1). A role conflict answered with a 487 changes it
    /// (RFC 8445 Section 7.2.5.1).
    /// </summary>
    public ulong Tiebreaker
    {
        get
        {
            lock (_lock)
            {
                return _tiebreaker;
            }
        }
    }

    /// <summary>When the checks started, UTC, or MinValue if they haven't.</summary>
    private DateTime _startedAt = DateTime.MinValue;

    /// <summary>Notes that the checks are starting, or starting again for a restart.</summary>
    public void Start()
    {
        lock (_lock)
        {
            _startedAt = _clock();
        }
    }

    /// <summary>
    /// Discards the pairs, any remote candidates still waiting to be paired, and the remote peer's
    /// end-of-candidates indication, for an ICE restart. The remote candidates known so far are from before the
    /// restart, so they won't be paired again, but they stay known to the source address filter.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _entries.Clear();
            _remoteCandidates.StartGeneration();
            State = ChecklistState.Running;
            _startedAt = DateTime.MinValue;
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>A copy of the pairs.</summary>
    public List<ChecklistEntry> GetEntries()
    {
        lock (_lock)
        {
            return _entries.ToList();
        }
    }

    /// <summary>A copy of the pairs, once they've been put in priority order.</summary>
    public List<ChecklistEntry> GetSortedEntries()
    {
        lock (_lock)
        {
            _entries.Sort();
            return _entries.ToList();
        }
    }

    /// <summary>
    /// A copy of the pairs as they are now, for diagnostics.
    /// </summary>
    public IReadOnlyList<IceCandidatePairStats> GetSnapshot()
    {
        lock (_lock)
        {
            return _entries.Select(x => new IceCandidatePairStats(x, x == NominatedEntry)).ToList();
        }
    }

    #region Pairing.

    /// <summary>
    /// Pairs a remote candidate with local ones, once its host name has been looked up if it has one.
    /// </summary>
    /// <remarks>
    /// From https://tools.ietf.org/html/rfc8445#section-6.1.2.2:
    /// IPv6 link-local addresses MUST NOT be paired with other than link-local addresses.
    /// </remarks>
    /// <param name="remoteCandidate">The remote candidate.</param>
    /// <param name="localCandidates">The local candidates to pair it with: <see cref="LocalCandidate"/>, relay
    /// candidates, or both.</param>
    /// <returns>A task for when it has been. It never fails, so it doesn't have to be awaited.</returns>
    public async Task PairAsync(RTCIceCandidate remoteCandidate, params RTCIceCandidate[] localCandidates)
    {
        // Counted from before the first await, so a candidate taken off the pending queue is always
        // either still queued or counted here while the checklist decides whether it has failed.
        _remoteCandidates.StartPairing();

        try
        {
            await _remoteCandidates.ResolveAsync(remoteCandidate, _getMdnsResolver()).ConfigureAwait(false);

            var remoteEndPoint = remoteCandidate.DestinationEndPoint;
            if (remoteEndPoint == null)
            {
                logger.LogWarning("RTP ICE Channel could not create a check list entry for a remote candidate with no destination end point, {RemoteCandidate}.", remoteCandidate);
                return;
            }

            foreach (var localCandidate in localCandidates)
            {
                Pair(localCandidate, remoteCandidate, _canReach(localCandidate, remoteEndPoint.Address));
            }
        }
        catch (Exception excp)
        {
            logger.LogError(excp, "Exception in {Method}.", nameof(PairAsync));
        }
        finally
        {
            _remoteCandidates.EndPairing();
        }
    }

    private void Pair(RTCIceCandidate localCandidate, RTCIceCandidate remoteCandidate, bool isReachable)
    {
        lock (_lock)
        {
            if (_remoteCandidates.IsPreviousGeneration(remoteCandidate))
            {
                // An ICE restart came while the candidate's name was being resolved. It's from the
                // ICE generation before the restart, so it isn't paired (RFC 8445 Section 9).
                logger.LogDebug("RTP ICE Channel not pairing remote candidate {RemoteCandidate}, it's from before an ICE restart.", remoteCandidate.ToShortString());
            }
            else if (isReachable)
            {
                Add(CreateEntry(localCandidate, remoteCandidate));
            }

            // Finally sort the checklist to put it in priority order and if necessary remove lower 
            // priority pairs.
            _entries.Sort();

            while (_entries.Count > MAX_ENTRIES)
            {
                _entries.RemoveAt(_entries.Count - 1);
            }
        }
    }

    /// <summary>
    /// Pairs a peer reflexive remote candidate, which the remote peer's own check has shown.
    /// </summary>
    public ChecklistEntry AddPeerReflexive(RTCIceCandidate localCandidate, RTCIceCandidate remoteCandidate)
    {
        lock (_lock)
        {
            var entry = CreateEntry(localCandidate, remoteCandidate);
            Add(entry);
            return entry;
        }
    }

    /// <summary>
    /// The pair a binding request came in on, made if it isn't there yet: a remote candidate can be known
    /// before it has been paired.
    /// </summary>
    public ChecklistEntry FindOrAdd(IPEndPoint remoteEndPoint, IPEndPoint canonicalEndPoint, RTCIceCandidate relayCandidate, RTCIceCandidate remoteCandidate)
    {
        lock (_lock)
        {
            var entry = FindForBindingRequest(remoteEndPoint, canonicalEndPoint, relayCandidate);
            if (entry == null)
            {
                entry = CreateEntry(relayCandidate ?? LocalCandidate, remoteCandidate);
                Add(entry);
            }
            return entry;
        }
    }

    /// <summary>
    /// Because only ONE checklist is currently supported each candidate pair can be set to
    /// a "waiting" state. If an additional checklist is ever added then only one candidate
    /// pair with the same foundation should be set to waiting across all checklists.
    /// See https://tools.ietf.org/html/rfc8445#section-6.1.2.6 for a somewhat convoluted
    /// explanation and example.
    /// </summary>
    private ChecklistEntry CreateEntry(RTCIceCandidate localCandidate, RTCIceCandidate remoteCandidate) =>
        new ChecklistEntry(localCandidate, remoteCandidate, IsController) { Clock = _clock, State = ChecklistEntryState.Waiting };

    /// <summary>
    /// Attempts to add a checklist entry. If there is already an equivalent entry in the checklist
    /// the entry may not be added or may replace an existing entry.
    /// </summary>
    /// <param name="entry">The new entry to attempt to add to the checklist.</param>
    internal void Add(ChecklistEntry entry)
    {
        // Check if there is already an entry that matches the remote candidate.
        // Note: The implementation in this class relies binding the socket used for all
        // local candidates on a SINGLE address (typically 0.0.0.0 or [::]). Consequently
        // there is no need to check the local candidate when determining duplicates. As long
        // as there is one checklist entry with each remote candidate the connectivity check will
        // work. To put it another way the local candidate information is not used on the 
        // "Nominated" pair.
        //
        // A relay candidate is the exception: it is its own base (RFC 8445 Section 5.1.1.2), so
        // pairs of the same remote candidate with the relay candidates of different TURN servers
        // aren't redundant (RFC 8445 Section 6.1.2.4). Each is kept and checked, so that a relay
        // reached over UDP and one reached over TCP can both be tried.

        var entryRemoteEP = entry.RemoteCandidate.DestinationEndPoint;

        lock (_lock)
        {
            var existingEntry = _entries.Where(x =>
                x.LocalCandidate.type == entry.LocalCandidate.type
                && (entry.LocalCandidate.type != RTCIceCandidateType.relay || x.LocalCandidate.IceServer == entry.LocalCandidate.IceServer)
                && x.RemoteCandidate.DestinationEndPoint != null
                && x.RemoteCandidate.DestinationEndPoint.Address.Equals(entryRemoteEP.Address)
                && x.RemoteCandidate.DestinationEndPoint.Port == entryRemoteEP.Port
                && x.RemoteCandidate.protocol == entry.RemoteCandidate.protocol).SingleOrDefault();

            if (existingEntry != null)
            {
                // Don't replace an existing checklist entry if it's already acting as the nominated entry.
                if (!existingEntry.Nominated)
                {
                    if (entry.Priority > existingEntry.Priority)
                    {
                        logger.LogDebug("Removing lower priority entry and adding candidate pair to checklist for: {RemoteCandidate}", entry.RemoteCandidate);
                        _entries.Remove(existingEntry);
                        _entries.Add(entry);
                    }
                    else
                    {
                        logger.LogDebug("Existing checklist entry has higher priority, NOT adding entry for: {RemoteCandidate}", entry.RemoteCandidate);
                    }
                }
            }
            else
            {
                // No existing entry.
                logger.LogDebug("Adding new candidate pair to checklist for: {LocalCandidate}->{RemoteCandidate}", entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString());
                _entries.Add(entry);
            }
        }
    }

    #endregion

    #region Finding pairs.

    /// <summary>
    /// The pair a binding request came in on, or null if there is none.
    /// </summary>
    /// <remarks>
    /// A relayed request is matched only to an entry of the relay candidate of the server that
    /// relayed it, a direct one only to a direct entry: the same remote end point can reach us
    /// directly and through each relay.
    /// </remarks>
    /// <param name="remoteEndPoint">The end point the request came from.</param>
    /// <param name="canonicalEndPoint">The same as the application's translator maps it.</param>
    /// <param name="relayCandidate">The relay candidate of the TURN server that relayed it, or null if none did.</param>
    public ChecklistEntry FindForBindingRequest(IPEndPoint remoteEndPoint, IPEndPoint canonicalEndPoint, RTCIceCandidate relayCandidate)
    {
        lock (_lock)
        {
            return _entries.FirstOrDefault(x =>
                (x.RemoteCandidate.IsEquivalentEndPoint(RTCIceProtocol.udp, remoteEndPoint) ||
                 x.RemoteCandidate.IsEquivalentEndPoint(RTCIceProtocol.udp, canonicalEndPoint)) &&
                (relayCandidate == null ? x.LocalCandidate.type != RTCIceCandidateType.relay : x.LocalCandidate == relayCandidate));
        }
    }

    /// <summary>The pair a check was sent on, by its transaction ID, or null if there is none.</summary>
    public ChecklistEntry FindForResponse(string transactionID)
    {
        lock (_lock)
        {
            return _entries.FirstOrDefault(x => x.IsTransactionIDMatch(transactionID));
        }
    }

    /// <summary>The first pair that hasn't been checked, or null if there is none.</summary>
    public ChecklistEntry FindWaiting()
    {
        lock (_lock)
        {
            return _entries.Find(x => x.State == ChecklistEntryState.Waiting);
        }
    }

    /// <summary>The first pair whose last check has gone unanswered for longer than the RTO, or null if there is none.</summary>
    public ChecklistEntry FindUnanswered(int rtoMilliseconds)
    {
        var now = _clock();

        lock (_lock)
        {
            return _entries.Find(x => x.State == ChecklistEntryState.InProgress &&
                now.Subtract(x.LastCheckSentAt).TotalMilliseconds > rtoMilliseconds);
        }
    }

    /// <summary>The number of pairs still being checked or waiting to be.</summary>
    public int CountUnfinished()
    {
        lock (_lock)
        {
            return _entries.Count(x => x.State == ChecklistEntryState.Waiting || x.State == ChecklistEntryState.InProgress);
        }
    }

    /// <summary>
    /// Whether ICE has authenticated an end point as one of the remote peer's: see
    /// <see cref="RtpIceChannel.IsAuthenticatedRemoteEndPoint"/>.
    /// </summary>
    /// <param name="receivedEndPoint">The end point, with an IPv4 address not mapped to IPv6.</param>
    /// <param name="canonicalEndPoint">The same as the application's translator maps it.</param>
    public bool IsAuthenticated(IPEndPoint receivedEndPoint, IPEndPoint canonicalEndPoint)
    {
        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                if (entry.State != ChecklistEntryState.Succeeded && entry.BindingRequestsReceived == 0)
                {
                    continue;
                }

                var candidateEP = entry.RemoteCandidate?.DestinationEndPoint;
                if (candidateEP == null)
                {
                    continue;
                }

                candidateEP = IceRemoteCandidates.NormaliseIPv4Mapped(candidateEP);
                if (candidateEP.Equals(receivedEndPoint) || candidateEP.Equals(canonicalEndPoint))
                {
                    return true;
                }
            }
        }

        return false;
    }

    #endregion

    #region Completing and failing.

    /// <summary>
    /// Sets the pair in use, which completes the checklist.
    /// </summary>
    public void Complete(ChecklistEntry entry)
    {
        State = ChecklistState.Completed;
        NominatedEntry = entry;
    }

    /// <summary>
    /// Fails the pairs whose checks have gone unanswered for <see cref="RtpIceChannel.FAILED_TIMEOUT_PERIOD"/>.
    /// </summary>
    public void FailUnanswered()
    {
        var now = _clock();

        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                if (entry.State == ChecklistEntryState.InProgress &&
                    now.Subtract(entry.FirstCheckSentAt).TotalSeconds > RtpIceChannel.FAILED_TIMEOUT_PERIOD)
                {
                    logger.LogDebug("ICE RTP channel checks for checklist entry have timed out, state being set to failed: {LocalCandidate}->{RemoteCandidate}.", entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString());
                    entry.State = ChecklistEntryState.Failed;
                }
            }
        }
    }

    /// <summary>
    /// Fails the pairs that succeeded too long ago to still be nominated, as when the answers to the check that
    /// nominates one are lost.
    /// </summary>
    /// <returns>True if a nominated one was failed, so another has to be nominated.</returns>
    public bool FailStaleSuccesses()
    {
        var now = _clock();
        bool wasNominated = false;

        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                if (entry.State == ChecklistEntryState.Succeeded && entry.LastCheckSentAt > DateTime.MinValue &&
                    now.Subtract(entry.LastCheckSentAt).TotalSeconds > RtpIceChannel.FAILED_TIMEOUT_PERIOD)
                {
                    wasNominated |= entry.Nominated;
                    entry.State = ChecklistEntryState.Failed;
                    entry.Nominated = false;

                    logger.LogDebug("ICE RTP channel checks for succeded checklist entry have timed out, state being set to failed: {LocalCandidate}->{RemoteCandidate}.", entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString());
                }
            }
        }

        return wasNominated;
    }

    /// <summary>
    /// Fails the checklist if it can't connect any more: every pair has failed and no more candidates are to
    /// come (RFC 8838 Section 8), or the checks have run for <see cref="RtpIceChannel.FAILED_TIMEOUT_PERIOD"/>,
    /// end-of-candidates indication or not.
    /// </summary>
    /// <param name="isGatheringComplete">Whether the local candidates have all been gathered.</param>
    /// <returns>True if it has failed.</returns>
    public bool TryFail(bool isGatheringComplete)
    {
        var now = _clock();

        // Under the lock a candidate being paired is either counted by the remote candidates or has its pair here.
        lock (_lock)
        {
            double secondsRunning = _startedAt != DateTime.MinValue ? now.Subtract(_startedAt).TotalSeconds : 0;
            bool hasTimedOut = secondsRunning > RtpIceChannel.FAILED_TIMEOUT_PERIOD;

            if (_entries.Count == 0)
            {
                if (!hasTimedOut)
                {
                    return false;
                }

                // No point going to an ICE disconnected state as there was never a connection and therefore
                // nothing to monitor for a re-connection.
                logger.LogWarning("ICE RTP channel failed to connect as no checklist entries became available within {ElapsedSeconds}s.", secondsRunning);
            }
            else if (!isGatheringComplete || !_entries.TrueForAll(x => x.State == ChecklistEntryState.Failed))
            {
                return false;
            }
            else if (_remoteCandidates.IsComplete)
            {
                logger.LogDebug("ICE RTP channel connect failed as all checklist entries are in a failed state.");
            }
            else if (hasTimedOut)
            {
                logger.LogDebug("ICE RTP channel connect failed as all checklist entries are in a failed state, and the remote peer sent no end-of-candidates indication within {FailedTimeout}s.",
                    RtpIceChannel.FAILED_TIMEOUT_PERIOD);
            }
            else
            {
                return false;
            }

            State = ChecklistState.Failed;
            return true;
        }
    }

    /// <summary>
    /// Tells every pair to a peer's address through a relay whether the relay lets it through: those waiting
    /// for the TURN server's answer can be checked, or have failed.
    /// </summary>
    public void RelayPeerStateChanged(IIceRelay relay, IPAddress peer, RelayPeerStatus status)
    {
        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                if (IsFor(entry))
                {
                    entry.RelayPeerStateChanged(status);
                }
            }

            // The pair in use can be from before an ICE restart, and not on its checklist.
            var nominatedEntry = NominatedEntry;
            if (nominatedEntry != null && IsFor(nominatedEntry) && !_entries.Contains(nominatedEntry))
            {
                nominatedEntry.RelayPeerStateChanged(status);
            }
        }

        bool IsFor(ChecklistEntry entry) =>
            entry.Relay == relay &&
            entry.RemoteCandidate.DestinationEndPoint != null &&
            TurnClientAllocation.Normalise(entry.RemoteCandidate.DestinationEndPoint.Address).Equals(peer);
    }

    #endregion

    #region The role.

    /// <summary>
    /// The role and the tiebreaker to claim it with, read together as a role conflict changes them together.
    /// </summary>
    public (bool isController, ulong tiebreaker) GetRole()
    {
        lock (_lock)
        {
            return (IsController, _tiebreaker);
        }
    }

    /// <summary>
    /// Takes the controlling or the controlled role. The pair priorities depend on the role, so they're
    /// worked out again. Controlled, any nomination of ours not yet in use is withdrawn.
    /// </summary>
    /// <param name="controlling">True to take the controlling role, false the controlled one.</param>
    /// <returns>True if the role changed, false if it was held already.</returns>
    public bool TakeRole(bool controlling)
    {
        lock (_lock)
        {
            if (IsController == controlling)
            {
                return false;
            }

            IsController = controlling;

            foreach (var entry in _entries)
            {
                entry.IsLocalController = controlling;

                if (!controlling && entry.Nominated && entry != NominatedEntry)
                {
                    // A controlled agent doesn't nominate, so a nomination of ours still in progress is void.
                    entry.Nominated = false;
                }
            }

            _entries.Sort();
        }

        logger.LogDebug("ICE RTP channel switched to the {Role} role after a role conflict.", controlling ? "controlling" : "controlled");
        return true;
    }

    /// <summary>
    /// Takes a role after a 487 Role Conflict answer to one of our checks, with another tiebreaker, and has the
    /// pair checked again.
    /// </summary>
    /// <remarks>
    /// The role and the tiebreaker change before the pair goes back to Waiting, the order the RFC gives,
    /// and under the lock the role is read with. A check sent on the pair between the two would
    /// claim the old role, with the new tiebreaker.
    /// </remarks>
    /// <returns>True if the role changed, false if it was held already.</returns>
    public bool TakeRole(bool controlling, ChecklistEntry entry, STUNMessage response, IPEndPoint remoteEndPoint)
    {
        lock (_lock)
        {
            _tiebreaker = Crypto.GetRandomULong();
            bool switched = TakeRole(controlling);

            // The pair media is using, outside a restart, carries on: its next check claims the new role.
            bool isInUse = entry == NominatedEntry && !IsNominationPending;

            if (!isInUse)
            {
                entry.GotStunResponse(response, remoteEndPoint);
            }

            return switched;
        }
    }

    #endregion
}
