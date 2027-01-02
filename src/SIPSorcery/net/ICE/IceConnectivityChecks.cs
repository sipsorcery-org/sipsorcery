//-----------------------------------------------------------------------------
// Filename: IceConnectivityChecks.cs
//
// Description: The connectivity checks on an RTP ICE channel's candidate pairs:
// sending them, answering the remote peer's, and the connection state they lead to.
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
using System.Buffers.Binary;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

/// <summary>
/// What the connectivity checks need from the channel they're for.
/// </summary>
internal interface IIceChecksHost
{
    /// <summary>The RTP socket's local end point.</summary>
    IPEndPoint LocalEndPoint { get; }

    /// <summary>Sends straight from the RTP socket.</summary>
    SocketError Send(IPEndPoint remoteEndPoint, byte[] packet);

    /// <summary>Sends to the remote peer as its media is sent: through the relay if the pair in use is relayed
    /// and is to that end point.</summary>
    SocketError SendToPeer(IPEndPoint remoteEndPoint, byte[] packet);

    /// <summary>A STUN message has been sent.</summary>
    void StunMessageSent(STUNMessage message, IPEndPoint remoteEndPoint, bool wasRelayed);

    /// <summary>The remote candidate's end point for the one a packet came from: see
    /// <see cref="RtpIceChannel.RemoteEndpointTranslator"/>.</summary>
    IPEndPoint TranslateRemoteEndPoint(IPEndPoint remoteEndPoint);
}

/// <summary>
/// The connectivity checks on the candidate pairs, this end's and the remote peer's, the nomination of a pair
/// with them, and the connection state.
/// </summary>
/// <remarks>
/// The channel has the timer that calls <see cref="Run"/>, and passes on the remote peer's STUN messages, which
/// come on the receiving threads.
/// </remarks>
internal sealed class IceConnectivityChecks
{
    /// <summary>
    /// The least and most time, in milliseconds, between two checks for consent on the connected pair. Each
    /// interval is random, 0.8 to 1.2 times a period of 5 s, and never under 4 s (RFC 7675 Section 5.1).
    /// </summary>
    internal const int CONSENT_CHECK_MIN_MS = 4000;
    internal const int CONSENT_CHECK_MAX_MS = 6000;

    /// <summary>How often a connected pair is looked at, to see whether it still answers, in milliseconds.</summary>
    private const int CONNECTED_RUN_PERIOD_MS = 1000;

    /// <summary>How long a check for consent is given to be answered before it counts as unanswered.</summary>
    private const int CONSENT_ANSWER_WAIT_MS = 1000;

    /// <summary>
    /// How many checks for consent in a row must go unanswered, as well as
    /// <see cref="RtpIceChannel.DISCONNECTED_TIMEOUT_PERIOD"/> passing, for a pair to be disconnected. Checks
    /// are up to 6 s apart, so time alone would do it for one lost packet with a remote peer that sends no
    /// checks of its own, as an ICE lite one doesn't.
    /// </summary>
    internal const int DISCONNECTED_UNANSWERED_CHECKS = 2;

    /// <summary>The same for a pair to fail, with <see cref="RtpIceChannel.FAILED_TIMEOUT_PERIOD"/>. The fourth
    /// has gone unanswered after about 25 s at most, within the 30 s that consent lasts.</summary>
    internal const int FAILED_UNANSWERED_CHECKS = 4;

    // RFC 8489 Section 14.8 error codes used in binding error responses.
    private const int STUN_ERROR_BAD_REQUEST = 400;
    private const int STUN_ERROR_UNAUTHENTICATED = 401;
    private const int STUN_ERROR_FORBIDDEN = 403;

    private static readonly ILogger logger = LogFactory.CreateLogger<IceConnectivityChecks>();

    private readonly IceChecklist _checklist;
    private readonly IceNomination _nomination;
    private readonly IceRemoteCandidates _remoteCandidates;
    private readonly IceGatherer _gatherer;
    private readonly RTCIceTransportPolicy _policy;
    private readonly IIceChecksHost _host;

    // The channel's clock.
    private readonly Func<DateTime> _clock;

    /// <summary>
    /// Held by the run of the checklist in progress. Another that comes meanwhile isn't made, and an ICE
    /// restart waits for it, so that the run can't fail the restart's checklist.
    /// </summary>
    private readonly object _runLock = new object();

    /// <summary>When the next check for consent is due, by the channel's clock.</summary>
    private DateTime _consentCheckDueAt = DateTime.MinValue;

    /// <summary>Held to read and set <see cref="_consentCheckDueAt"/>, so that overlapping runs send one check.</summary>
    private readonly object _consentLock = new object();

    private volatile bool _closed;

    /// <param name="checklist">The candidate pairs.</param>
    /// <param name="remoteCandidates">The remote candidates and credentials.</param>
    /// <param name="gatherer">The local candidates, and the STUN and TURN servers.</param>
    /// <param name="policy">Which candidates can be used.</param>
    /// <param name="host">The channel.</param>
    /// <param name="clock">The channel's clock, UTC.</param>
    public IceConnectivityChecks(
        IceChecklist checklist,
        IceRemoteCandidates remoteCandidates,
        IceGatherer gatherer,
        RTCIceTransportPolicy policy,
        IIceChecksHost host,
        Func<DateTime> clock)
    {
        _checklist = checklist;
        _nomination = new IceNomination(checklist, clock);
        _remoteCandidates = remoteCandidates;
        _gatherer = gatherer;
        _policy = policy;
        _host = host;
        _clock = clock;
    }

    public RTCIceConnectionState State { get; private set; } = RTCIceConnectionState.@new;

    /// <summary>Raised with the connection state when it changes, and when another pair is used.</summary>
    public event Action<RTCIceConnectionState> OnStateChange;

    /// <summary>The local username fragment of this ICE generation, which the remote peer's checks carry.</summary>
    public string LocalUsernameFragment { get; set; }

    public string LocalPassword { get; set; }

    /// <summary>When gathering started, UTC, which the time taken to connect is counted from.</summary>
    public DateTime StartedAt { get; set; } = DateTime.MinValue;

    /// <summary>Stops sending checks and answering the remote peer's.</summary>
    public void Close() => _closed = true;

    /// <summary>Discards the checklist, for an ICE restart.</summary>
    public void Reset()
    {
        lock (_runLock)
        {
            _checklist.Reset();
            _nomination.Reset();
        }
    }

    /// <summary>Goes back to the new state for an ICE restart, without raising the event.</summary>
    public void ResetState() => State = RTCIceConnectionState.@new;

    public void SetState(RTCIceConnectionState state)
    {
        State = state;
        OnStateChange?.Invoke(state);
    }

    /// <summary>
    /// Retransmission timer for STUN transactions, measured in milliseconds.
    /// </summary>
    /// <remarks>
    /// As specified in https://tools.ietf.org/html/rfc8445#section-14.
    /// </remarks>
    internal int RTO => Math.Max(500, RtpIceChannel.Ta * (_gatherer.State == RTCIceGatheringState.gathering ?
        _gatherer.Candidates.Count(x => x.type == RTCIceCandidateType.srflx || x.type == RTCIceCandidateType.relay) :
        _checklist.CountUnfinished()));

    /// <summary>
    /// The periodic logic to run to establish or monitor an ICE connection.
    /// </summary>
    /// <returns>False if the connection has failed or closed, so there is nothing more to run.</returns>
    public bool Run()
    {
        switch (State)
        {
            case RTCIceConnectionState.@new:
            case RTCIceConnectionState.checking:
                // One run at a time, as each sends a check and they're to be Ta apart (RFC 8445 Section 14.2).
                if (Monitor.TryEnter(_runLock))
                {
                    bool hasFailed;
                    try
                    {
                        hasFailed = RunChecklist();
                    }
                    finally
                    {
                        Monitor.Exit(_runLock);
                    }

                    if (hasFailed)
                    {
                        OnStateChange?.Invoke(RTCIceConnectionState.failed);
                    }
                }
                return true;

            case RTCIceConnectionState.connected:
            case RTCIceConnectionState.disconnected:
                // Periodic checks on the nominated peer.
                return RunConnected(_checklist.NominatedEntry);

            default:
                logger.LogDebug("ICE RTP channel stopping connectivity checks in connection state {IceConnectionState}.", State);
                return false;
        }
    }

    /// <summary>
    /// Processes the checklist and sends any required STUN requests to perform connectivity checks.
    /// </summary>
    /// <remarks>
    /// The scheduling mechanism for ICE is specified in https://tools.ietf.org/html/rfc8445#section-6.1.4.
    /// </remarks>
    /// <returns>True if the checklist has failed, for the event to be raised once <see cref="_runLock"/> is
    /// released.</returns>
    private bool RunChecklist()
    {
        PairPendingCandidates();

        foreach (var iceServer in _gatherer.Resolver.IceServers.Values)
        {
            iceServer.Allocation.SendDueRequests();
        }

        // The connection state will be set to checking when the remote ICE user and password are available.
        // Until that happens there is no work to do.
        if (State != RTCIceConnectionState.checking)
        {
            return false;
        }

        if (_checklist.Count > 0)
        {
            if (_remoteCandidates.UsernameFragment == null || _remoteCandidates.Password == null)
            {
                logger.LogWarning("ICE RTP channel checklist processing cannot occur as either the remote ICE user or password are not set.");
                State = RTCIceConnectionState.failed;
                return false;
            }

            _checklist.FailUnanswered();

            if (_checklist.IsController && _checklist.IsNominationPending && _nomination.IsHeld)
            {
                // A relayed pair's nomination is being held for a better one:
                // nominate the best that has succeeded once the better ones have failed or the wait is over.
                Nominate(null);
            }

            // The checklist gets sorted into priority order whenever a remote candidate and its corresponding candidate
            // pairs are added, so the first found is the one with the highest priority. Pairs that need an initial
            // check come before those that need one sent again.
            var nextEntry = _checklist.FindWaiting() ?? _checklist.FindUnanswered(RTO);

            if (nextEntry != null)
            {
                SendConnectivityCheck(nextEntry, false);
                return false;
            }

            // Try to finalise the process, as any response during it could have been lost.
            if (_gatherer.State == RTCIceGatheringState.complete && _checklist.IsNominationPending && _checklist.FailStaleSuccesses())
            {
                Nominate(null);
            }
        }

        if (!_checklist.TryFail(_gatherer.State == RTCIceGatheringState.complete))
        {
            return false;
        }

        State = RTCIceConnectionState.failed;
        return true;
    }

    /// <summary>
    /// Pairs the remote candidates that have come since the last run. Those with a host name are paired once it
    /// has been looked up, which the run doesn't wait for: the other pairs' checks go on.
    /// </summary>
    private void PairPendingCandidates()
    {
        while (_remoteCandidates.TryTakePending(out var candidate))
        {
            // A checklist entry for each relay candidate as well. One gathered while the name is being looked
            // up is paired when it's gathered.
            var relayCandidates = _gatherer.RelayCandidates;
            var localCandidates = _policy == RTCIceTransportPolicy.relay ?
                relayCandidates :
                new[] { _checklist.LocalCandidate }.Concat(relayCandidates).ToArray();

            if (localCandidates.Length > 0)
            {
                _ = _checklist.PairAsync(candidate, localCandidates);
            }
        }
    }

    /// <summary>
    /// Nominates a pair, if this end is controlling and there is one to, with a check that has USE-CANDIDATE.
    /// </summary>
    /// <param name="succeeded">The pair whose check has just succeeded, or null for the best of those that have.</param>
    private void Nominate(ChecklistEntry succeeded)
    {
        var entry = _nomination.Choose(succeeded);
        if (entry != null)
        {
            SendConnectivityCheck(entry, true);
        }
    }

    /// <summary>
    /// Once connected, moves to the pair the remote peer has nominated if it's better than the one in use.
    /// </summary>
    private void SelectRemoteNominatedEntry()
    {
        var best = _nomination.ChooseRemoteNominated();
        if (best != null)
        {
            logger.LogDebug("ICE RTP channel remote peer nominated a new candidate: {RemoteCandidate}.", best.RemoteCandidate.ToShortString());
            SetNominatedEntry(best);
        }
    }

    /// <summary>
    /// Checks an entry that takes part in a renomination, if it's due one.
    /// </summary>
    private void RecheckForRenomination(ChecklistEntry entry)
    {
        if (_nomination.IsRecheckDue(entry))
        {
            logger.LogDebug("ICE RTP channel checking candidate for a renomination: {RemoteCandidate}.", entry.RemoteCandidate.ToShortString());
            SendConnectivityCheck(entry, false);
        }
    }

    /// <summary>
    /// Sets the nominated checklist entry. This action completes the checklist processing and 
    /// indicates the connection checks were successful.
    /// </summary>
    /// <param name="entry">The checklist entry that was nominated.</param>
    private void SetNominatedEntry(ChecklistEntry entry)
    {
        if (_checklist.IsNominationPending)
        {
            int duration = (int)_clock().Subtract(StartedAt).TotalMilliseconds;

            if (_checklist.NominatedEntry == null)
            {
                logger.LogDebug("ICE RTP channel connected after {Duration:0.##}ms {LocalCandidate}->{RemoteCandidate}.", duration, entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString());
            }
            else
            {
                logger.LogDebug("ICE RTP channel restart connected {LocalCandidate}->{RemoteCandidate}, previously {PreviousRemoteCandidate}.", entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString(), _checklist.NominatedEntry.RemoteCandidate.ToShortString());
            }

            entry.Nominated = true;
            entry.LastConnectedResponseAt = _clock();
            ScheduleConsentCheck();
            _checklist.Complete(entry);
            SetState(RTCIceConnectionState.connected);
        }
        else
        {
            // The nominated entry has been changed.
            logger.LogDebug("ICE RTP channel remote nominated candidate changed from {OldCandidate} to {NewCandidate}.", _checklist.NominatedEntry.RemoteCandidate.ToShortString(), entry.RemoteCandidate.ToShortString());

            entry.Nominated = true;
            entry.LastConnectedResponseAt = _clock();
            _checklist.Complete(entry);
            OnStateChange?.Invoke(RTCIceConnectionState.connected);
        }
    }

    /// <summary>
    /// Performs a connectivity check for a single candidate pair entry.
    /// </summary>
    /// <param name="candidatePair">The candidate pair to perform a connectivity check for.</param>
    /// <param name="setUseCandidate">If true indicates we are acting as the "controlling" ICE agent
    /// and are nominating this candidate as the chosen one.</param>
    /// <remarks>As specified in https://tools.ietf.org/html/rfc8445#section-7.2.4.
    /// 
    /// Relay candidates are a special (and more difficult) case. The extra steps required to send packets via
    /// a TURN server are:
    /// - A Channel Bind request needs to be sent for each peer end point the channel will be used to
    ///   communicate with.
    /// - Packets need to be sent and received as TURN Channel Data messages.
    /// </remarks>
    /// 
    private void SendConnectivityCheck(ChecklistEntry candidatePair, bool setUseCandidate)
    {
        if (_closed)
        {
            return;
        }

        if (candidatePair.FirstCheckSentAt == DateTime.MinValue)
        {
            candidatePair.FirstCheckSentAt = _clock();
            candidatePair.State = ChecklistEntryState.InProgress;
        }

        candidatePair.MarkCheckSent();
        candidatePair.ChecksSent++;
        candidatePair.RequestTransactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);

        if (candidatePair.LocalCandidate.type == RTCIceCandidateType.relay)
        {
            var status = candidatePair.Relay.Reach(candidatePair.RemoteCandidate.DestinationEndPoint);
            candidatePair.SetRelayPeerStatus(status);

            if (status.State != RelayPeerState.Ready)
            {
                // Refused, so the pair has failed, or the TURN server has still to answer, and the pair
                // is checked once it has (see RelayPeerStateChanged) or times out.
                return;
            }

            IPEndPoint relayServerEP = candidatePair.LocalCandidate.IceServer.ServerEndPoint;
            logger.LogDebug("ICE RTP channel sending connectivity check for {LocalCandidate}->{RemoteCandidate} from {LocalEndPoint} to relay at {RelayServerEndPoint} (use candidate {SetUseCandidate}).", candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString(), _host.LocalEndPoint, relayServerEP, setUseCandidate);
        }
        else
        {
            IPEndPoint remoteEndPoint = candidatePair.RemoteCandidate.DestinationEndPoint;
            logger.LogDebug("ICE RTP channel sending connectivity check for {LocalCandidate}->{RemoteCandidate} from {LocalEndPoint} to {RemoteEndPoint} (use candidate {SetUseCandidate}).", candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString(), _host.LocalEndPoint, remoteEndPoint, setUseCandidate);
        }

        SendSTUNBindingRequest(candidatePair, setUseCandidate);
    }

    /// <summary>
    /// Builds and sends a STUN binding request to a remote peer based on the candidate pair properties.
    /// </summary>
    /// <param name="candidatePair">The candidate pair identifying the remote peer to send the STUN Binding Request
    /// to.</param>
    /// <param name="setUseCandidate">Set to true to add a "UseCandidate" attribute to the STUN request.</param>
    private void SendSTUNBindingRequest(ChecklistEntry candidatePair, bool setUseCandidate)
    {
        candidatePair.MarkBindingCheckSent();
        STUNMessage stunRequest = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
        stunRequest.Header.TransactionId = Encoding.ASCII.GetBytes(candidatePair.RequestTransactionID);
        stunRequest.AddUsernameAttribute($"{_remoteCandidates.UsernameFragment}:{LocalUsernameFragment}");
        stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Priority, BitConverter.GetBytes(candidatePair.LocalPriority)));

        var (isController, tiebreaker) = _checklist.GetRole();
        stunRequest.Attributes.Add(new STUNAttribute(
            isController ? STUNAttributeTypesEnum.IceControlling : STUNAttributeTypesEnum.IceControlled,
            NetConvert.GetBytes(tiebreaker)));

        // A 487 Role Conflict answer is acted on by the role the check claimed (RFC 8445 Section 7.2.5.1).
        candidatePair.RecordCheckRole(candidatePair.RequestTransactionID, isController);

        if (setUseCandidate)
        {
            stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.UseCandidate, null));
            candidatePair.RecordNominationCheck(candidatePair.RequestTransactionID);
        }

        byte[] stunReqBytes = stunRequest.ToByteBufferStringKey(_remoteCandidates.Password, true);

        if (candidatePair.LocalCandidate.type == RTCIceCandidateType.relay)
        {
            candidatePair.Relay.SendTo(candidatePair.RemoteCandidate.DestinationEndPoint, stunReqBytes, false);
        }
        else
        {
            IPEndPoint remoteEndPoint = candidatePair.RemoteCandidate.DestinationEndPoint;
            var sendResult = _host.Send(remoteEndPoint, stunReqBytes);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending STUN server binding request to {RemoteEndPoint}. {SendResult}.", remoteEndPoint, sendResult);
            }
            else
            {
                _host.StunMessageSent(stunRequest, remoteEndPoint, false);
            }
        }
    }

    /// <summary>
    /// How long until <see cref="Run"/> is to be called again, in milliseconds, or null to go on as it is, every
    /// <see cref="RtpIceChannel.Ta"/>, as no pair is connected.
    /// </summary>
    public int? NextRunDelay
    {
        get
        {
            if (State != RTCIceConnectionState.connected && State != RTCIceConnectionState.disconnected)
            {
                return null;
            }

            lock (_consentLock)
            {
                double untilDue = Math.Ceiling(_consentCheckDueAt.Subtract(_clock()).TotalMilliseconds);

                // One that is overdue is waiting for the remote credentials of a restart.
                return untilDue > 0 && untilDue < CONNECTED_RUN_PERIOD_MS ? (int)untilDue : CONNECTED_RUN_PERIOD_MS;
            }
        }
    }

    private void ScheduleConsentCheck()
    {
        lock (_consentLock)
        {
            _consentCheckDueAt = _clock().AddMilliseconds(Crypto.GetRandomInt(CONSENT_CHECK_MIN_MS, CONSENT_CHECK_MAX_MS));
        }
    }

    /// <summary>
    /// Sets the connection state from whether the connected pair still answers, and sends it a check for consent
    /// if one is due.
    /// </summary>
    /// <returns>False if the pair has failed, so there is nothing more to check.</returns>
    internal bool RunConnected(ChecklistEntry candidatePair)
    {
        if (candidatePair == null)
        {
            logger.LogWarning("RTP ICE channel was requested to send a connectivity check on an empty candidate pair.");
            return true;
        }

        if (HasGoneQuiet(candidatePair, RtpIceChannel.FAILED_TIMEOUT_PERIOD, FAILED_UNANSWERED_CHECKS))
        {
            int duration = (int)_clock().Subtract(candidatePair.LastConnectedResponseAt).TotalSeconds;
            logger.LogWarning("ICE RTP channel failed after {Duration:0.##}s {LocalCandidate}->{RemoteCandidate}.", duration, candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString());

            SetState(RTCIceConnectionState.failed);
            return false;
        }

        if (HasGoneQuiet(candidatePair, RtpIceChannel.DISCONNECTED_TIMEOUT_PERIOD, DISCONNECTED_UNANSWERED_CHECKS))
        {
            if (State == RTCIceConnectionState.connected)
            {
                int duration = (int)_clock().Subtract(candidatePair.LastConnectedResponseAt).TotalSeconds;
                logger.LogWarning("ICE RTP channel disconnected after {Duration:0.##}s {LocalCandidate}->{RemoteCandidate}.", duration, candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString());

                SetState(RTCIceConnectionState.disconnected);
            }
        }
        else if (State == RTCIceConnectionState.disconnected)
        {
            // Only a disconnected pair connects again. The callback that called this found the channel
            // connected or disconnected, but an ICE restart may have set its state to new since, and
            // the pair from before the restart doesn't take the restart's state back.
            logger.LogDebug("ICE RTP channel has re-connected {LocalCandidate}->{RemoteCandidate}.", candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString());

            // Re-connected.
            SetState(RTCIceConnectionState.connected);
        }

        if (_remoteCandidates.IsAwaitingRestartCredentials)
        {
            // The remote peer nominated a pair of this end's restart before its answer
            // with the new remote credentials has been set. A check with the old ones
            // would be rejected, so none is sent until then.
            return true;
        }

        if (TakeConsentCheckDue())
        {
            SendConsentCheck(candidatePair);
        }
        return true;
    }

    /// <summary>
    /// Whether nothing has come from the remote peer on a pair, neither an answer nor a check of its own, for
    /// longer than a timeout and through a number of our checks.
    /// </summary>
    private bool HasGoneQuiet(ChecklistEntry candidatePair, int timeoutSeconds, int unansweredLimit)
    {
        var now = _clock();

        if (now.Subtract(candidatePair.LastConnectedResponseAt).TotalSeconds <= timeoutSeconds ||
            now.Subtract(candidatePair.LastBindingRequestReceivedAt).TotalSeconds <= timeoutSeconds)
        {
            return false;
        }

        if (_remoteCandidates.IsAwaitingRestartCredentials)
        {
            // No checks are being sent, so there are none to count.
            return true;
        }

        int unanswered = candidatePair.UnansweredChecks;
        if (now.Subtract(candidatePair.LastCheckSentAt).TotalMilliseconds < CONSENT_ANSWER_WAIT_MS)
        {
            // The last one may still be answered.
            unanswered--;
        }
        return unanswered >= unansweredLimit;
    }

    /// <summary>True if a check for consent is due, and then sets when the next is.</summary>
    private bool TakeConsentCheckDue()
    {
        lock (_consentLock)
        {
            double untilDue = _consentCheckDueAt.Subtract(_clock()).TotalMilliseconds;

            // Further off than it was ever set means the clock has been put back.
            if (untilDue > 0 && untilDue <= CONSENT_CHECK_MAX_MS)
            {
                return false;
            }

            ScheduleConsentCheck();
            return true;
        }
    }

    /// <summary>
    /// Builds and sends a check for consent on the connected pair.
    /// </summary>
    internal void SendConsentCheck(ChecklistEntry candidatePair)
    {
        // Each check for consent has a transaction ID of its own and is sent once: one that
        // wasn't answered isn't sent again with its ID (RFC 7675 Section 5.1). An answer to an
        // earlier one still counts, as the pair keeps its recent IDs.
        candidatePair.RequestTransactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);
        candidatePair.MarkCheckSent();
        candidatePair.ChecksSent++;

        SendSTUNBindingRequest(candidatePair, false);
    }

    /// <summary>
    /// Acts on a response to one of our checks.
    /// </summary>
    /// <remarks>
    /// Actions to take on a successful STUN response https://tools.ietf.org/html/rfc8445#section-7.2.5.3
    /// - Discover peer reflexive remote candidates as per https://tools.ietf.org/html/rfc8445#section-7.2.5.3.1.
    /// - Construct a valid pair which means match a candidate pair in the check list and mark it as valid (since a successful STUN exchange 
    ///   has now taken place on it). A new entry may need to be created for this pair for a peer reflexive candidate.
    /// - Update state of candidate pair that generated the check to Succeeded.
    /// - If the controlling candidate set the USE_CANDIDATE attribute then the ICE agent that receives the successful response sets the nominated
    ///   flag of the pair to true. Once the nominated flag is set it concludes the ICE processing for that component.
    /// </remarks>
    public void GotResponse(STUNMessage response, IPEndPoint remoteEndPoint)
    {
        // Correlate with request using transaction ID as per https://tools.ietf.org/html/rfc8445#section-7.2.5.
        string transactionID = Encoding.ASCII.GetString(response.Header.TransactionId);
        var entry = _checklist.FindForResponse(transactionID);

        if (entry == null)
        {
            if (State != RTCIceConnectionState.connected)
            {
                // If the channel is connected a mismatched txid can result if the connection is very busy, i.e. streaming 1080p video,
                // it's likely to only be transient and does not impact the connection state.
                logger.LogWarning("ICE RTP channel received a STUN {MessageType} with a transaction ID that did not match a checklist entry.", response.Header.MessageType);
            }
            return;
        }

        if (ChecklistEntry.IsRoleConflictResponse(response))
        {
            GotRoleConflictResponse(entry, response, remoteEndPoint);
            return;
        }

        entry.GotStunResponse(response, remoteEndPoint);

        if (response.Header.MessageType != STUNMessageTypesEnum.BindingSuccessResponse)
        {
            return;
        }

        if (entry.RemoteNominated && State == RTCIceConnectionState.connected)
        {
            // The check that verifies an entry the remote peer nominated after connecting.
            SelectRemoteNominatedEntry();
        }

        if (_checklist.State == ChecklistState.Running)
        {
            if (entry.Nominated)
            {
                if (entry.IsNominationCheck(transactionID))
                {
                    logger.LogDebug("ICE RTP channel remote peer nominated entry from binding response {RemoteCandidate}", entry.RemoteCandidate.ToShortString());

                    // This is the response to a connectivity check that had the "UseCandidate" attribute set.
                    SetNominatedEntry(entry);
                }

                // Otherwise it's a late answer to an earlier check on the pair, one without USE-CANDIDATE,
                // and the nomination waits for the answer to its own check (RFC 8445 Section 7.2.5.3.4).
            }
            else if (_checklist.IsController)
            {
                logger.LogDebug("ICE RTP channel binding response state {State} as Controller for {RemoteCandidate}", entry.State, entry.RemoteCandidate.ToShortString());
                Nominate(entry);
            }
        }
    }

    /// <summary>
    /// Acts on a 487 Role Conflict answer to one of our checks (RFC 8445 Section 7.2.5.1): the remote
    /// peer claims the role the check claimed and its tiebreaker won. This agent takes the other role,
    /// changes its tiebreaker, and checks the pair again claiming the new role. The pair isn't failed.
    /// </summary>
    /// <param name="entry">The checklist entry the check was sent on.</param>
    /// <param name="response">The 487 error response.</param>
    /// <param name="remoteEndPoint">The end point the response came from.</param>
    private void GotRoleConflictResponse(ChecklistEntry entry, STUNMessage response, IPEndPoint remoteEndPoint)
    {
        // The role the check claimed, or the one held now for a check too old to be remembered.
        bool checkWasControlling = entry.GetCheckRole(Encoding.ASCII.GetString(response.Header.TransactionId)) ?? _checklist.IsController;

        logger.LogDebug("ICE RTP channel role conflict response from {RemoteEndPoint} to a check claiming the {Role} role, taking the {NewRole} role.",
            remoteEndPoint, checkWasControlling ? "controlling" : "controlled", checkWasControlling ? "controlled" : "controlling");

        if (_checklist.TakeRole(!checkWasControlling, entry, response, remoteEndPoint))
        {
            NominateAfterRoleSwitch();
        }
    }

    /// <summary>
    /// Takes the controlling or the controlled role after a role conflict (RFC 8445 Sections 7.2.5.1 and
    /// 7.3.1.1).
    /// </summary>
    /// <param name="controlling">True to take the controlling role, false the controlled one.</param>
    private void SwitchRole(bool controlling)
    {
        if (_checklist.TakeRole(controlling))
        {
            NominateAfterRoleSwitch();
        }
    }

    /// <summary>
    /// After a switch of role: controlling now, the pairs that have succeeded can be nominated.
    /// </summary>
    private void NominateAfterRoleSwitch()
    {
        if (_checklist.IsController && _checklist.IsNominationPending && _checklist.State == ChecklistState.Running)
        {
            // Pairs that succeeded while controlled had no nomination considered for them.
            Nominate(null);
        }
    }

    /// <summary>
    /// Handles STUN binding requests received from remote candidates as part of the ICE connectivity checks.
    /// </summary>
    /// <param name="bindingRequest">The binding request received.</param>
    /// <param name="remoteEndPoint">The end point the request was received from.</param>
    /// <param name="wasRelayed">True of the request was relayed via a TURN server this ICE channel
    /// has an allocation on (i.e. an ICE server that this channel is acting as the client with).</param>
    /// <param name="relayServer">The TURN server that relayed it, which the answer goes back through
    /// and whose relay candidate it's paired with. Null if it wasn't relayed.</param>
    public void GotBindingRequest(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
    {
        if (_closed)
        {
            return;
        }

        if (_policy == RTCIceTransportPolicy.relay && !wasRelayed)
        {
            // If the policy is "relay only" then direct binding requests are not accepted.
            logger.LogWarning("ICE RTP channel rejecting non-relayed STUN binding request from {RemoteEndPoint}.", remoteEndPoint);
            SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_FORBIDDEN, "Forbidden");
        }
        else
        {
            var usernameAttribute = bindingRequest.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Username);
            bool hasMessageIntegrity = bindingRequest.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.MessageIntegrity);

            // The relay candidate of the server that relayed it. Read once, as an ICE restart clears them.
            var relayChecklistCandidate = wasRelayed ? _gatherer.GetRelayCandidate(relayServer) : null;

            if (usernameAttribute == null || !hasMessageIntegrity)
            {
                // RFC 8489 Section 9.1.3: a request without both USERNAME and MESSAGE-INTEGRITY is rejected with a 400.
                logger.LogWarning("ICE RTP channel STUN binding request from {RemoteEndPoint} was missing the USERNAME or MESSAGE-INTEGRITY attribute, rejecting.", remoteEndPoint);
                SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_BAD_REQUEST, "Bad Request");
            }
            else if (!IsLocalIceUsername(usernameAttribute.Value))
            {
                // RFC 8445 Section 7.3: the USERNAME must be two values separated by a colon, the first being the
                // local username fragment. RFC 8489 Section 9.1.3: an invalid USERNAME is rejected with a 401.
                logger.LogWarning("ICE RTP channel STUN binding request from {RemoteEndPoint} had a USERNAME that did not match the local ICE username fragment, rejecting.", remoteEndPoint);
                SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_UNAUTHENTICATED, "Unauthenticated");
            }
            else if (!bindingRequest.CheckIntegrity(Encoding.UTF8.GetBytes(LocalPassword)))
            {
                // RFC 8489 Section 9.1.3: a failed MESSAGE-INTEGRITY check is rejected with a 401.
                logger.LogWarning("ICE RTP channel STUN binding request from {RemoteEndPoint} failed an integrity check, rejecting.", remoteEndPoint);
                SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_UNAUTHENTICATED, "Unauthenticated");
            }
            else if (!ResolveRoleConflict(bindingRequest, remoteEndPoint, wasRelayed, relayServer))
            {
                // Answered with a 487 Role Conflict (RFC 8445 Section 7.3.1.1), the request goes no further.
            }
            else if (_remoteCandidates.IsBeforeRestart(GetRemoteUsernameFragment(usernameAttribute.Value)))
            {
                // A check of the remote peer's ICE generation from before a restart: its USERNAME has the
                // remote username fragment the restart replaced. libwebrtc sends these from the ports it
                // gathered before the restart, until it prunes them, and they don't answer checks with
                // the new credentials. It's answered, as media goes on over the pair in use until the
                // restart nominates another, but nothing from it joins the restart's checklist or
                // nominates a pair (RFC 8445 Section 9).
                logger.LogDebug("ICE RTP channel STUN binding request from {RemoteEndPoint} is from before an ICE restart, answering it without pairing it.", remoteEndPoint);
                SendBindingSuccessResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
            }
            else if (wasRelayed && relayChecklistCandidate == null)
            {
                // Relayed by the allocation an ICE restart keeps before the restart's relay candidate from it
                // is gathered, so there's no local candidate of this ICE generation to pair it with yet. It's
                // answered, and paired when the remote peer checks again.
                logger.LogDebug("ICE RTP channel relayed STUN binding request from {RemoteEndPoint} came before the relay candidate was gathered, answering it without pairing it.", remoteEndPoint);
                SendBindingSuccessResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
            }
            else
            {
                if (wasRelayed)
                {
                    // It came through the relay, so the TURN server has a permission for the peer: a pair
                    // made for it below, or waiting on the server's answer, can be checked.
                    relayChecklistCandidate.IceServer.Allocation.GotDataFrom(remoteEndPoint);
                }

                // Apply the source translator if one is set. This reconciles hairpin
                // scenarios where a peer reaches us through a TURN relay running on the
                // same machine: the observed source IP is a local interface address but
                // the corresponding remote candidate was advertised with the relay's
                // public IP. Without translation we'd treat the address as a new prflx
                // and end up with a phantom candidate that doesn't have a return path.
                var canonicalEndPoint = _host.TranslateRemoteEndPoint(remoteEndPoint);

                // Find the checklist entry for this remote candidate and update its status.
                var matchingChecklistEntry = _checklist.FindForBindingRequest(remoteEndPoint, canonicalEndPoint, relayChecklistCandidate);

                // Only the current ICE generation's candidates: one from before a restart at the same end
                // point is the remote peer reusing it, and gets a peer reflexive candidate of this generation.
                var generationRemoteCandidates = matchingChecklistEntry == null ? _remoteCandidates.GetGeneration() : null;

                if (matchingChecklistEntry == null &&
                    !generationRemoteCandidates.Any(x => x.IsEquivalentEndPoint(RTCIceProtocol.udp, remoteEndPoint)) &&
                    !generationRemoteCandidates.Any(x => x.IsEquivalentEndPoint(RTCIceProtocol.udp, canonicalEndPoint)))
                {
                    // This STUN request has come from a socket not in the remote ICE candidates list.
                    // Add a new remote peer reflexive candidate.
                    RTCIceCandidate peerRflxCandidate = new RTCIceCandidate(new RTCIceCandidateInit());
                    peerRflxCandidate.SetAddressProperties(RTCIceProtocol.udp, remoteEndPoint.Address, (ushort)remoteEndPoint.Port, RTCIceCandidateType.prflx, null, 0);
                    peerRflxCandidate.SetDestinationEndPoint(remoteEndPoint);
                    logger.LogDebug("Adding peer reflex ICE candidate for {RemoteEndPoint}.", remoteEndPoint);
                    _remoteCandidates.AddPeerReflexive(peerRflxCandidate);

                    // Add a new entry to the check list for the new peer reflexive candidate.
                    matchingChecklistEntry = _checklist.AddPeerReflexive(relayChecklistCandidate ?? _checklist.LocalCandidate, peerRflxCandidate);
                }
                else if (matchingChecklistEntry == null)
                {
                    // A resolved known candidate can be visible before its pair is added.
                    // Reuse or create the pair for both untranslated and translated sources.
                    var canonicalCandidate = generationRemoteCandidates.First(
                        x => x.IsEquivalentEndPoint(RTCIceProtocol.udp, canonicalEndPoint) ||
                             x.IsEquivalentEndPoint(RTCIceProtocol.udp, remoteEndPoint));

                    matchingChecklistEntry = _checklist.FindOrAdd(remoteEndPoint, canonicalEndPoint, relayChecklistCandidate, canonicalCandidate);
                }

                // The UseCandidate attribute is only meant to be set by the "Controller" peer. This implementation
                // will accept it irrespective of the peer roles. If the remote peer wants us to use a certain remote
                // end point then so be it.
                if (bindingRequest.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.UseCandidate))
                {
                    if (State != RTCIceConnectionState.connected)
                    {
                        // If we are the "controlled" agent and get a "use candidate" attribute that sets the matching candidate as nominated 
                        // as per https://tools.ietf.org/html/rfc8445#section-7.3.1.5.
                        logger.LogDebug("ICE RTP channel remote peer nominated entry from binding request: {RemoteCandidate}.", matchingChecklistEntry.RemoteCandidate.ToShortString());
                        matchingChecklistEntry.RemoteNominated = true;
                        SetNominatedEntry(matchingChecklistEntry);
                    }
                    else if (!matchingChecklistEntry.RemoteCandidate.IsEquivalent(_checklist.NominatedEntry.RemoteCandidate))
                    {
                        // The remote peer nominates another entry. A controlling peer may nominate several
                        // (Chrome keeps nominating every pair it rates at least as good as its selected one),
                        // so switching on each nomination flips the destination between them, and switching
                        // to one we cannot reach loses the media. Only entries verified by our own check
                        // qualify, and the highest priority of those is used, as per
                        // https://tools.ietf.org/html/rfc8445#section-8.1.1.
                        //
                        // Both ends of the choice are checked: the entry nominated, and the one in use,
                        // which may be why the peer moved (a network change). One that stops answering
                        // loses its claim (IsStillAnswering), so the peer's next nomination moves us off it.
                        matchingChecklistEntry.RemoteNominated = true;
                        RecheckForRenomination(matchingChecklistEntry);
                        RecheckForRenomination(_checklist.NominatedEntry);
                        SelectRemoteNominatedEntry();
                    }
                }

                matchingChecklistEntry.LastBindingRequestReceivedAt = _clock();
                matchingChecklistEntry.BindingRequestsReceived++;

                SendBindingSuccessResponse(bindingRequest, remoteEndPoint, wasRelayed, matchingChecklistEntry.LocalCandidate.IceServer);
            }
        }
    }

    /// <summary>
    /// Detects and repairs a role conflict from a binding request (RFC 8445 Section 7.3.1.1): the remote
    /// peer claims the role this agent has. The agent with the larger tiebreaker keeps the role. When
    /// that's this agent, the request is answered with a 487 Role Conflict and goes no further.
    /// Otherwise this agent takes the other role and the request is processed.
    /// </summary>
    /// <param name="bindingRequest">The authenticated binding request.</param>
    /// <param name="remoteEndPoint">The end point the request came from.</param>
    /// <param name="wasRelayed">True if the request came through our TURN relay.</param>
    /// <param name="relayServer">The TURN server that relayed it, to answer through.</param>
    /// <returns>True if the request can be processed, false if it was answered with a 487.</returns>
    private bool ResolveRoleConflict(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
    {
        bool isController = _checklist.IsController;
        var roleAttribute = bindingRequest.Attributes.FirstOrDefault(x =>
            x.AttributeType == (isController ? STUNAttributeTypesEnum.IceControlling : STUNAttributeTypesEnum.IceControlled));

        if (roleAttribute == null)
        {
            return true;
        }

        if (roleAttribute.Value == null || roleAttribute.Value.Length != 8)
        {
            // RFC 8445 Section 16.1: the attribute holds a 64 bit tiebreaker.
            logger.LogWarning("ICE RTP channel STUN binding request from {RemoteEndPoint} had a {AttributeType} attribute of {Length} bytes, rejecting.",
                remoteEndPoint, roleAttribute.AttributeType, roleAttribute.Value?.Length ?? 0);
            SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_BAD_REQUEST, "Bad Request");
            return false;
        }

        ulong remoteTiebreaker = BinaryPrimitives.ReadUInt64BigEndian(roleAttribute.Value);

        if (_checklist.Tiebreaker >= remoteTiebreaker)
        {
            if (isController)
            {
                // Both controlling and ours is the larger tiebreaker: this agent stays controlling.
                logger.LogDebug("ICE RTP channel role conflict, binding request from {RemoteEndPoint} claims the controlling role too, answering 487.", remoteEndPoint);
                SendRoleConflictResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
                return false;
            }

            // Both controlled and ours is the larger tiebreaker: this agent becomes controlling.
            logger.LogDebug("ICE RTP channel role conflict, binding request from {RemoteEndPoint} claims the controlled role too.", remoteEndPoint);
            SwitchRole(true);
        }
        else
        {
            if (!isController)
            {
                // Both controlled and theirs is the larger tiebreaker: this agent stays controlled.
                logger.LogDebug("ICE RTP channel role conflict, binding request from {RemoteEndPoint} claims the controlled role too, answering 487.", remoteEndPoint);
                SendRoleConflictResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
                return false;
            }

            // Both controlling and theirs is the larger tiebreaker: this agent becomes controlled.
            logger.LogDebug("ICE RTP channel role conflict, binding request from {RemoteEndPoint} claims the controlling role too.", remoteEndPoint);
            SwitchRole(false);
        }

        return true;
    }

    /// <summary>
    /// Answers a binding request with a 487 Role Conflict (RFC 8445 Section 7.3.1.1). The request has
    /// been authenticated, so the response carries a MESSAGE-INTEGRITY with the local password (RFC 8489
    /// Section 9.1.4), as well as the FINGERPRINT ICE requires (RFC 8445 Section 7.2.2).
    /// </summary>
    private void SendRoleConflictResponse(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
    {
        var response = new STUNMessage(STUNMessageTypesEnum.BindingErrorResponse);
        response.Header.TransactionId = bindingRequest.Header.TransactionId;
        response.Attributes.Add(new STUNErrorCodeAttribute(ChecklistEntry.ROLE_CONFLICT_ERROR_CODE, "Role Conflict"));
        SendBindingResponse(response, response.ToByteBufferStringKey(LocalPassword, true), remoteEndPoint, wasRelayed, relayServer);
    }

    /// <summary>
    /// Sends a response to a binding request, through our TURN relay if the request came through it.
    /// </summary>
    /// <param name="response">The response, for the <see cref="RtpIceChannel.OnStunMessageSent"/> event.</param>
    /// <param name="responseBytes">The response's bytes.</param>
    /// <param name="remoteEndPoint">The end point the request came from.</param>
    /// <param name="wasRelayed">True if the request came through our TURN relay.</param>
    /// <param name="relayServer">The TURN server the request was relayed by.</param>
    private void SendBindingResponse(STUNMessage response, byte[] responseBytes, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
    {
        if (wasRelayed && relayServer != null)
        {
            relayServer.Allocation.SendTo(remoteEndPoint, responseBytes, false);
            _host.StunMessageSent(response, remoteEndPoint, true);
        }
        else
        {
            _host.SendToPeer(remoteEndPoint, responseBytes);
            _host.StunMessageSent(response, remoteEndPoint, false);
        }
    }

    /// <summary>
    /// Answers an authenticated binding request with a success response carrying the address it came
    /// from (RFC 8445 Section 7.3.1.2).
    /// </summary>
    private void SendBindingSuccessResponse(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
    {
        STUNMessage stunResponse = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
        stunResponse.Header.TransactionId = bindingRequest.Header.TransactionId;
        stunResponse.AddXORMappedAddressAttribute(remoteEndPoint.Address, remoteEndPoint.Port);
        SendBindingResponse(stunResponse, stunResponse.ToByteBufferStringKey(LocalPassword, true), remoteEndPoint, wasRelayed, relayServer);
    }

    /// <summary>
    /// Sends a STUN binding error response. RFC 8489 Section 14.8 requires an error response to carry an
    /// ERROR-CODE, and RFC 8445 Section 7.2.2 requires ICE responses to carry a FINGERPRINT.
    /// </summary>
    private void SendBindingErrorResponse(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, int errorCode, string reasonPhrase)
    {
        STUNMessage stunErrResponse = new STUNMessage(STUNMessageTypesEnum.BindingErrorResponse);
        stunErrResponse.Header.TransactionId = bindingRequest.Header.TransactionId;
        stunErrResponse.Attributes.Add(new STUNErrorCodeAttribute(errorCode, reasonPhrase));
        _host.SendToPeer(remoteEndPoint, stunErrResponse.ToByteBuffer(null, true));

        _host.StunMessageSent(stunErrResponse, remoteEndPoint, false);
    }

    /// <summary>
    /// The remote username fragment in a binding request's USERNAME, the part after the colon (RFC 8445
    /// Section 7.2.2), or null if it has none.
    /// </summary>
    private static string GetRemoteUsernameFragment(byte[] usernameValue)
    {
        if (usernameValue == null)
        {
            return null;
        }

        string username = Encoding.UTF8.GetString(usernameValue);
        int colonIndex = username.IndexOf(':');
        return colonIndex >= 0 ? username.Substring(colonIndex + 1) : null;
    }

    /// <summary>
    /// Checks the USERNAME of a received binding request as per RFC 8445 Section 7.3. It must consist
    /// of two values separated by a colon, the first of which is the local ICE username fragment.
    /// </summary>
    private bool IsLocalIceUsername(byte[] usernameValue)
    {
        if (usernameValue == null || string.IsNullOrEmpty(LocalUsernameFragment))
        {
            return false;
        }

        string username = Encoding.UTF8.GetString(usernameValue);
        int colonIndex = username.IndexOf(':');

        return colonIndex == LocalUsernameFragment.Length &&
            string.CompareOrdinal(username, 0, LocalUsernameFragment, 0, colonIndex) == 0;
    }
}
