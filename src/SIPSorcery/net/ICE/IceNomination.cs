//-----------------------------------------------------------------------------
// Filename: IceNomination.cs
//
// Description: Chooses which of an RTP ICE channel's candidate pairs to nominate
// and use.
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
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

/// <summary>
/// Chooses the candidate pair to nominate while this end is controlling, and between the pairs the remote peer
/// has nominated once connected. It sends nothing: <see cref="IceConnectivityChecks"/> acts on the choice.
/// </summary>
internal sealed class IceNomination
{
    /// <summary>Minimum spacing of the checks that verify an entry the remote peer nominates once connected.</summary>
    private const int RENOMINATION_CHECK_INTERVAL_MS = 500;

    /// <summary>How long an entry that has answered before keeps its claim while a check on it is unanswered.</summary>
    private const int RENOMINATION_CHECK_GRACE_MS = 1000;

    /// <summary>The same for an entry that never has: a working path answers well within it.</summary>
    private const int RENOMINATION_FIRST_CHECK_GRACE_MS = 250;

    /// <summary>How recently a candidate must have answered to be moved to.</summary>
    private const int RENOMINATION_FRESH_MS = IceConnectivityChecks.CONNECTED_CHECK_PERIOD * 1000;

    private static readonly ILogger logger = LogFactory.CreateLogger<IceNomination>();

    private readonly IceChecklist _checklist;

    // The channel's clock.
    private readonly Func<DateTime> _clock;

    /// <summary>
    /// When a check on a relayed pair first succeeded while this agent was controlling and a better
    /// relayed pair was still being checked, for <see cref="WaitForBetterRelayedPair"/>.
    /// </summary>
    private DateTime _relayedSuccessAt = DateTime.MinValue;

    /// <summary>
    /// Held to choose a pair and mark it nominated, so that two threads, as checks succeed on two pairs at
    /// once, don't each nominate one. <see cref="IceChecklist"/>'s lock is taken inside it.
    /// </summary>
    private readonly object _chooseLock = new object();

    public IceNomination(IceChecklist checklist, Func<DateTime> clock)
    {
        _checklist = checklist;
        _clock = clock;
    }

    /// <summary>Whether a relayed pair's nomination has been held for a better one.</summary>
    public bool IsHeld => _relayedSuccessAt != DateTime.MinValue;

    /// <summary>Forgets a nomination held for a better pair, for an ICE restart.</summary>
    public void Reset() => _relayedSuccessAt = DateTime.MinValue;

    /// <summary>
    /// Chooses the pair for a controlling agent to nominate, and marks it nominated.
    /// </summary>
    /// <param name="succeeded">The pair whose check has just succeeded, or null to choose the best of those
    /// that have.</param>
    /// <returns>The pair, to be sent a check with USE-CANDIDATE, or null if there's none to nominate now.</returns>
    public ChecklistEntry Choose(ChecklistEntry succeeded)
    {
        lock (_chooseLock)
        {
            return ChooseUnderLock(succeeded);
        }
    }

    private ChecklistEntry ChooseUnderLock(ChecklistEntry succeeded)
    {
        var inUse = _checklist.NominatedEntry;

        if (!_checklist.IsController ||
            !(_checklist.IsNominationPending || !inUse.Nominated || inUse.State != ChecklistEntryState.Succeeded))
        {
            return null;
        }

        var now = _clock();
        var entries = _checklist.GetSortedEntries();

        if (entries.Exists(x => x.Nominated && x.State == ChecklistEntryState.Succeeded &&
            (x.LastCheckSentAt == DateTime.MinValue || now.Subtract(x.LastCheckSentAt).TotalSeconds <= RtpIceChannel.FAILED_TIMEOUT_PERIOD)))
        {
            // One is being nominated already.
            return null;
        }

        var entry = succeeded ?? entries.Find(x => x.State == ChecklistEntryState.Succeeded && !x.Nominated);

        if (entry == null || entry.State != ChecklistEntryState.Succeeded || WaitForBetterRelayedPair(entry))
        {
            return null;
        }

        entry.Nominated = true;
        return entry;
    }

    /// <summary>
    /// Whether to hold off nominating a relayed pair whose check has succeeded, as a relayed pair of
    /// higher priority is still being checked: as when the relay reached over TCP answers first and the
    /// one reached over UDP, preferred, is still to. It's held for up to
    /// <see cref="RtpIceChannel.RELAYED_NOMINATION_WAIT_MS"/> from the first such success, and the checklist processing
    /// nominates the best pair that has succeeded once the better ones have failed or the wait is over.
    /// Only relayed pairs wait, and only for relayed pairs: a direct pair is nominated as soon as it
    /// succeeds, as before, and a relayed pair doesn't wait on direct pairs, whose checks to addresses
    /// it can't reach can go on for <see cref="RtpIceChannel.FAILED_TIMEOUT_PERIOD"/>.
    /// </summary>
    private bool WaitForBetterRelayedPair(ChecklistEntry entry)
    {
        if (!IsRelayed(entry) ||
            !_checklist.GetEntries().Exists(x =>
                x.Priority > entry.Priority &&
                IsRelayed(x) &&
                (x.State == ChecklistEntryState.Waiting || x.State == ChecklistEntryState.InProgress)))
        {
            return false;
        }

        var now = _clock();
        if (_relayedSuccessAt == DateTime.MinValue)
        {
            _relayedSuccessAt = now;
            logger.LogDebug("ICE RTP channel holding off nominating relayed pair {LocalCandidate}->{RemoteCandidate} for up to {Wait} ms, as a relayed pair of higher priority is still being checked.",
                entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString(), RtpIceChannel.RELAYED_NOMINATION_WAIT_MS);
        }

        return now.Subtract(_relayedSuccessAt).TotalMilliseconds < RtpIceChannel.RELAYED_NOMINATION_WAIT_MS;
    }

    /// <summary>True if either of the pair's candidates is a relay.</summary>
    private static bool IsRelayed(ChecklistEntry entry) =>
        entry.LocalCandidate?.type == RTCIceCandidateType.relay || entry.RemoteCandidate?.type == RTCIceCandidateType.relay;

    /// <summary>
    /// Once connected, the highest priority entry the remote peer has nominated and our own check has
    /// verified, if that is better than the one in use, or null to stay on that. The entry in use is kept
    /// while it is verified and no verified nomination outranks it.
    /// </summary>
    public ChecklistEntry ChooseRemoteNominated()
    {
        var best = _checklist.GetEntries()
            .Where(x => x.RemoteNominated && IsFresh(x) && IsStillAnswering(x))
            .OrderByDescending(x => x.Priority)
            .FirstOrDefault();

        var current = _checklist.NominatedEntry;

        if (best == null || current == null ||
            best.RemoteCandidate.ToString() == current.RemoteCandidate.ToString() ||
            (IsStillAnswering(current) && best.Priority <= current.Priority))
        {
            return null;
        }

        return best;
    }

    /// <summary>
    /// Whether the entry has not stopped answering our checks: none is unanswered,
    /// or the first unanswered one is still within its grace. An entry nobody has checked yet
    /// keeps its benefit of the doubt; one that answered and has since died loses it
    /// <see cref="RENOMINATION_CHECK_GRACE_MS"/> after the first check it leaves unanswered.
    /// One that has never answered loses it sooner, <see cref="RENOMINATION_FIRST_CHECK_GRACE_MS"/>:
    /// the first nomination is taken unchecked, and a dead one held for the full grace delays
    /// DTLS by a retransmit (2.5 s, measured with Chrome on the Android emulator).
    /// </summary>
    private bool IsStillAnswering(ChecklistEntry entry) =>
        entry.UnansweredSince == DateTime.MinValue ||
        entry.LastResponseAt >= entry.UnansweredSince ||
        _clock().Subtract(entry.UnansweredSince).TotalMilliseconds <
            (entry.LastResponseAt == DateTime.MinValue ? RENOMINATION_FIRST_CHECK_GRACE_MS : RENOMINATION_CHECK_GRACE_MS);

    /// <summary>
    /// Whether a candidate answered a check of ours recently enough to move to. One that
    /// answered once and has not been checked since may have died meanwhile: a phone's
    /// mobile-data path, verified before it went back to Wi-Fi and turned mobile data off,
    /// was moved to again and swallowed 5 s of audio, measured with Chrome on the Android
    /// emulator. An entry the peer is nominating is checked on each nomination, so stays fresh.
    /// </summary>
    private bool IsFresh(ChecklistEntry entry) =>
        entry.LastResponseAt != DateTime.MinValue &&
        _clock().Subtract(entry.LastResponseAt).TotalMilliseconds < RENOMINATION_FRESH_MS;

    /// <summary>
    /// Whether an entry that takes part in a renomination is due a check: it's given one at most every
    /// <see cref="RENOMINATION_CHECK_INTERVAL_MS"/>.
    /// </summary>
    public bool IsRecheckDue(ChecklistEntry entry) =>
        _clock().Subtract(entry.LastCheckSentAt).TotalMilliseconds >= RENOMINATION_CHECK_INTERVAL_MS;
}
