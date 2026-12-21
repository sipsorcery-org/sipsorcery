//-----------------------------------------------------------------------------
// Filename: IceChecklistEntry.cs
//
// Description: Represents an entry that gets added to an ICE session checklist.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 23 Jun 2020	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using System.Buffers.Binary;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    /// <summary>
    /// List of state conditions for a check list entry as the connectivity checks are 
    /// carried out.
    /// </summary>
    public enum ChecklistEntryState
    {
        /// <summary>
        /// A check has not been sent for this pair, but the pair is not Frozen.
        /// </summary>
        Waiting,

        /// <summary>
        /// A check has been sent for this pair, but the transaction is in progress.
        /// </summary>
        InProgress,

        /// <summary>
        /// A check has been sent for this pair, and it produced a successful result.
        /// </summary>
        Succeeded,

        /// <summary>
        /// A check has been sent for this pair, and it failed (a response to the 
        /// check was never received, or a failure response was received).
        /// </summary>
        Failed,

        /// <summary>
        /// A check for this pair has not been sent, and it cannot be sent until the 
        /// pair is unfrozen and moved into the Waiting state.
        /// </summary>
        Frozen
    }

    /// <summary>
    /// Represents the state of the ICE checks for a checklist.
    /// </summary>
    /// <remarks>
    /// As specified in https://tools.ietf.org/html/rfc8445#section-6.1.2.1.
    /// </remarks>
    internal enum ChecklistState
    {
        /// <summary>
        /// The checklist is neither Completed nor Failed yet.
        /// Checklists are initially set to the Running state.
        /// </summary>
        Running,

        /// <summary>
        /// The checklist contains a nominated pair for each
        /// component of the data stream.
        /// </summary>
        Completed,

        /// <summary>
        /// The checklist does not have a valid pair for each component
        /// of the data stream, and all of the candidate pairs in the
        /// checklist are in either the Failed or the Succeeded state.  In
        /// other words, at least one component of the checklist has candidate
        /// pairs that are all in the Failed state, which means the component
        /// has failed, which means the checklist has failed.
        /// </summary>
        Failed
    }

    /// <summary>
    /// A check list entry represents an ICE candidate pair (local candidate + remote candidate)
    /// that is being checked for connectivity. If the overall ICE session does succeed it will
    /// be due to one of these checklist entries successfully completing the ICE checks.
    /// </summary>
    public class ChecklistEntry : IComparable
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<ChecklistEntry>();

        /// <summary>
        /// The STUN error code an ICE agent answers a binding request with when both agents claim the
        /// same role and its tiebreaker wins (RFC 8445 Section 7.3.1.1).
        /// </summary>
        internal const int ROLE_CONFLICT_ERROR_CODE = 487;

        //Previous RequestIds
        protected List<string> _cachedRequestTransactionIDs = new List<string>();

        /// <summary>
        /// Whether each of our checks still in <see cref="_cachedRequestTransactionIDs"/> claimed the
        /// controlling role, by transaction ID. A 487 Role Conflict answer to a check is acted on by the
        /// role that check claimed (RFC 8445 Section 7.2.5.1), not the role held when it arrives, which
        /// may have changed since.
        /// </summary>
        private readonly ConcurrentDictionary<string, bool> _checkRoles = new ConcurrentDictionary<string, bool>();

        /// <summary>
        /// The transaction IDs of our checks still in <see cref="_cachedRequestTransactionIDs"/> that carried
        /// USE-CANDIDATE. A nomination of ours takes effect with the success response to one of these (RFC
        /// 8445 Section 7.2.5.3.4), not with a late answer to an earlier check on the pair.
        /// </summary>
        private readonly ConcurrentDictionary<string, bool> _nominationChecks = new ConcurrentDictionary<string, bool>();

        public RTCIceCandidate LocalCandidate;
        public RTCIceCandidate RemoteCandidate;

        /// <summary>
        /// The current state of this checklist entry. Indicates whether a STUN check has been
        /// sent, responded to, timed out etc.
        /// </summary>
        /// <remarks>
        /// See https://tools.ietf.org/html/rfc8445#section-6.1.2.6 for the state
        /// transition diagram for a check list entry.
        /// </remarks>
        public ChecklistEntryState State = ChecklistEntryState.Frozen;

        /// <summary>
        /// The candidate pairs whose local and remote candidates are both the
        /// default candidates for a particular component is called the "default
        /// candidate pair" for that component.  This is the pair that would be
        /// used to transmit data if both agents had not been ICE aware.
        /// </summary>
        public bool Default;

        /// <summary>
        /// Gets set to true when the connectivity checks for the candidate pair are
        /// successful. Valid entries are eligible to be set as nominated.
        /// </summary>
        public bool Valid;

        /// <summary>
        /// Gets set to true if this entry is selected as the single nominated entry to be
        /// used for the session communications. Setting a check list entry as nominated
        /// indicates the ICE checks have been successful and the application can begin
        /// normal communications.
        /// </summary>
        public bool Nominated { get; set; }

        public uint LocalPriority { get; private set; }

        public uint RemotePriority { get; private set; }

        /// <summary>
        /// The priority for the candidate pair:
        ///  - Let G be the priority for the candidate provided by the controlling agent.
        ///  - Let D be the priority for the candidate provided by the controlled agent.
        /// Pair Priority = 2^32*MIN(G,D) + 2*MAX(G,D) + (G>D?1:0)
        /// </summary>
        /// <remarks>
        /// See https://tools.ietf.org/html/rfc8445#section-6.1.2.3.
        /// </remarks>
        public ulong Priority
        {
            get
            {
                ulong priority = Math.Min(LocalPriority, RemotePriority);
                priority = priority << 32;
                priority += 2u * (ulong)Math.Max(LocalPriority, RemotePriority) + (ulong)((IsLocalController) ? LocalPriority > RemotePriority ? 1 : 0
                    : RemotePriority > LocalPriority ? 1 : 0);

                return priority;
            }
        }

        /// <summary>
        /// Timestamp the first connectivity check (STUN binding request) was sent at, in UTC. All the
        /// entry's times are in UTC, so that a change of the local clock, such as for daylight saving,
        /// doesn't move the ICE timeouts.
        /// </summary>
        public DateTime FirstCheckSentAt = DateTime.MinValue;

        /// <summary>
        /// Timestamp the last connectivity check (STUN binding request) was sent at, in UTC.
        /// </summary>
        public DateTime LastCheckSentAt = DateTime.MinValue;

        /// <summary>
        /// The number of checks that have been sent without a response.
        /// </summary>
        public int ChecksSent;

        /// <summary>
        /// The transaction ID that was set in the last STUN request connectivity check.
        /// </summary>
        public string RequestTransactionID 
        { 
            get 
            { 
                return _cachedRequestTransactionIDs?.Count > 0 ? _cachedRequestTransactionIDs[0] : null; 
            }
            set
            {
                var currentValue = _cachedRequestTransactionIDs?.Count > 0 ? _cachedRequestTransactionIDs[0] : null;
                if (value != currentValue)
                {
                    const int MAX_CACHED_REQUEST_IDS = 30;
                    while (_cachedRequestTransactionIDs.Count >= MAX_CACHED_REQUEST_IDS && _cachedRequestTransactionIDs.Count > 0)
                    {
                        var oldest = _cachedRequestTransactionIDs[_cachedRequestTransactionIDs.Count - 1];
                        _cachedRequestTransactionIDs.RemoveAt(_cachedRequestTransactionIDs.Count - 1);
                        if (oldest != null)
                        {
                            _checkRoles.TryRemove(oldest, out _);
                            _nominationChecks.TryRemove(oldest, out _);
                        }
                    }

                    if (MAX_CACHED_REQUEST_IDS > 0)
                    {
                        _cachedRequestTransactionIDs.Insert(0, value);
                    }
                }
            }
        }

        /// <summary>
        /// Before a remote peer will be able to use the relay it's IP address needs
        /// to be authorised by sending a Create Permissions request to the TURN server.
        /// This field records the number of Create Permissions requests that have been
        /// sent for this entry.
        /// </summary>
        public int TurnPermissionsRequestSent { get; set; } = 0;

        /// <summary>
        /// This field records the time a Create Permissions response was received, in UTC.
        /// </summary>
        public DateTime TurnPermissionsResponseAt { get; set; } = DateTime.MinValue;

        /// <summary>
        /// If a candidate has been nominated this field records the time the last
        /// STUN binding response was received from the remote peer, in UTC.
        /// </summary>
        public DateTime LastConnectedResponseAt { get; set; }

        /// <summary>
        /// Whether the local agent is controlling, which the pair's <see cref="Priority"/> depends on. A
        /// role conflict can switch it (RFC 8445 Sections 7.2.5.1 and 7.3.1.1).
        /// </summary>
        public bool IsLocalController { get; internal set; }

        /// <summary>
        /// Timestamp for the most recent binding request received from the remote peer, in UTC.
        /// </summary>
        public DateTime LastBindingRequestReceivedAt { get; set; }

        /// <summary>
        /// Set when the remote peer has sent a binding request with the USE-CANDIDATE attribute
        /// for this entry. Distinct from <see cref="Nominated"/>, which marks the entry in use:
        /// a controlling peer may nominate several entries, and only verified ones are used.
        /// </summary>
        public bool RemoteNominated { get; set; }

        /// <summary>
        /// When a check of ours on this entry was last answered, in UTC, whether the entry is
        /// nominated or not. Compared with <see cref="LastCheckSentAt"/> it tells whether
        /// the entry still answers.
        /// </summary>
        public DateTime LastResponseAt { get; set; } = DateTime.MinValue;

        /// <summary>
        /// When the first of our checks still unanswered was sent, in UTC, the periodic ones on the
        /// nominated entry included: later checks do not move it, so an entry that has
        /// stopped answering cannot stay in grace by being checked again.
        /// </summary>
        public DateTime UnansweredSince { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Every connectivity check sent on this entry, the periodic ones on a nominated entry
        /// included. Unlike <see cref="ChecksSent"/>, which goes back to zero when a check is
        /// answered, this only ever counts up. For diagnostics.
        /// </summary>
        public int TotalChecksSent { get; private set; }

        /// <summary>
        /// The connectivity checks (STUN binding requests) sent on this entry. On an entry with a
        /// relay candidate, <see cref="TotalChecksSent"/> also counts the TURN Create Permission
        /// requests sent before its first check; this counts only the checks, so an entry whose
        /// permission was refused or never answered shows none. For diagnostics.
        /// </summary>
        public int BindingChecksSent { get; private set; }

        /// <summary>
        /// Why the TURN server refused a permission for this entry's remote peer (the error code and
        /// reason), or null if it hasn't. The entry fails without a check. For diagnostics.
        /// </summary>
        public string TurnPermissionError { get; private set; }

        /// <summary>
        /// The success responses received to our connectivity checks on this entry. For diagnostics.
        /// </summary>
        public int ResponsesReceived { get; private set; }

        /// <summary>
        /// The connectivity checks (binding requests) the remote peer has sent on this entry. For
        /// diagnostics: checks arriving with none of ours answered points at a firewall on our side
        /// of the path, or theirs letting nothing in.
        /// </summary>
        public int BindingRequestsReceived { get; internal set; }

        /// <summary>
        /// The round trip time of the most recent connectivity check on this entry to be answered,
        /// or null if none has been. Only a response to the latest check counts, so a late answer to
        /// an earlier check (which would be timed from the wrong send) is not measured.
        /// </summary>
        public TimeSpan? RoundTripTime { get; private set; }

        /// <summary>
        /// Records a check sent on this entry: <see cref="LastCheckSentAt"/>, and
        /// <see cref="UnansweredSince"/> unless a check is already outstanding.
        /// </summary>
        /// <summary>A connectivity check (STUN binding request) is going out on this entry.</summary>
        internal void MarkBindingCheckSent() => BindingChecksSent++;

        internal void MarkCheckSent()
        {
            var now = Clock();
            TotalChecksSent++;
            if (UnansweredSince == DateTime.MinValue || LastResponseAt >= UnansweredSince)
            {
                UnansweredSince = now;
            }
            LastCheckSentAt = now;
        }

        /// <summary>
        /// Puts the entry back to Waiting after a check of ours got a 487 Role Conflict, so that it is
        /// checked again claiming the role the conflict left (RFC 8445 Section 7.2.5.1). A nomination of
        /// ours on it is withdrawn: the check that carried it failed, and the role it was made in may be gone.
        /// </summary>
        internal void CheckAgainAfterRoleConflict()
        {
            State = ChecklistEntryState.Waiting;
            Nominated = false;
            ChecksSent = 0;
            // As after a TURN permission: the next check starts the entry's timeout afresh.
            FirstCheckSentAt = DateTime.MinValue;
        }

        /// <summary>
        /// The clock the entry's times are taken from, UTC: the channel's, which a test can set.
        /// </summary>
        internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// Creates a new entry for the ICE session checklist.
        /// </summary>
        /// <param name="localCandidate">The local candidate for the checklist pair.</param>
        /// <param name="remoteCandidate">The remote candidate for the checklist pair.</param>
        /// <param name="isLocalController">True if we are acting as the controlling agent in the ICE session.</param>
        public ChecklistEntry(RTCIceCandidate localCandidate, RTCIceCandidate remoteCandidate, bool isLocalController)
        {
            LocalCandidate = localCandidate;
            RemoteCandidate = remoteCandidate;
            IsLocalController = isLocalController;

            LocalPriority = localCandidate.priority;
            RemotePriority = remoteCandidate.priority;
        }

        /// <summary>
        /// Records the role a check sent on this entry claimed, ICE-CONTROLLING or ICE-CONTROLLED.
        /// </summary>
        /// <param name="transactionID">The check's transaction ID.</param>
        /// <param name="controlling">True if the check claimed the controlling role.</param>
        internal void RecordCheckRole(string transactionID, bool controlling)
        {
            if (transactionID != null)
            {
                _checkRoles[transactionID] = controlling;
            }
        }

        /// <summary>
        /// The role a check sent on this entry claimed, or null if it isn't one of the recent checks.
        /// </summary>
        /// <param name="transactionID">The check's transaction ID.</param>
        /// <returns>True if the check claimed the controlling role, false if the controlled role.</returns>
        internal bool? GetCheckRole(string transactionID) =>
            transactionID != null && _checkRoles.TryGetValue(transactionID, out var controlling) ? controlling : null;

        /// <summary>
        /// Records that a check sent on this entry carried USE-CANDIDATE, a nomination of ours.
        /// </summary>
        /// <param name="transactionID">The check's transaction ID.</param>
        internal void RecordNominationCheck(string transactionID)
        {
            if (transactionID != null)
            {
                _nominationChecks[transactionID] = true;
            }
        }

        /// <summary>
        /// Whether a check sent on this entry carried USE-CANDIDATE, as one of the recent checks.
        /// </summary>
        /// <param name="transactionID">The check's transaction ID.</param>
        internal bool IsNominationCheck(string transactionID) =>
            transactionID != null && _nominationChecks.ContainsKey(transactionID);

        /// <summary>
        /// Whether a STUN message is a 487 Role Conflict error response to a binding request (RFC 8445
        /// Section 7.2.5.1).
        /// </summary>
        internal static bool IsRoleConflictResponse(STUNMessage message) =>
            message?.Header.MessageType == STUNMessageTypesEnum.BindingErrorResponse &&
            message.Attributes.Any(x => x is STUNErrorCodeAttribute error && error.ErrorCode == ROLE_CONFLICT_ERROR_CODE);

        public bool IsTransactionIDMatch(string id)
        {
            var index = _cachedRequestTransactionIDs.IndexOf(id);

            if (index >= 1)
            {
                logger.LogInformation("Received transaction id from a previous cached RequestTransactionID {Id} Index: {Index}", id, index);
            }

            return index >= 0;
        }

        /// <summary>
        /// Compare method to allow the checklist to be sorted in priority order.
        /// </summary>
        public int CompareTo(Object other)
        {
            if (other is ChecklistEntry)
            {
                //return Priority.CompareTo((other as ChecklistEntry).Priority);
                return (other as ChecklistEntry).Priority.CompareTo(Priority);
            }
            else
            {
                throw new ApplicationException("CompareTo is not implemented for ChecklistEntry and arbitrary types.");
            }
        }

        /// <summary>
        /// Whether a TURN server is at a public address and the peer it's asked to relay to is at an address it
        /// can't reach: private (RFC 1918), shared (RFC 6598), loopback, link-local, or IPv6 unique-local or
        /// site-local. A public relay refusing a permission for such a peer is expected.
        /// </summary>
        internal static bool IsPrivatePeerOfPublicRelay(IPAddress relay, IPAddress peer) =>
            relay != null && peer != null && !IsNonPublicAddress(relay) && IsNonPublicAddress(peer);

        private static bool IsNonPublicAddress(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            if (IPAddress.IsLoopback(address))
            {
                return true;
            }

            var b = address.GetAddressBytes();

            if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                return b[0] == 10 ||
                    (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                    (b[0] == 192 && b[1] == 168) ||
                    (b[0] == 169 && b[1] == 254) ||
                    (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
            }

            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || (b[0] & 0xFE) == 0xFC;
        }

        /// <summary>The attributes a STUN message carried, with their value lengths, or "none".</summary>
        private static string DescribeAttributes(STUNMessage message) =>
            message.Attributes == null || message.Attributes.Count == 0
                ? "none"
                : string.Join(", ", message.Attributes.Select(x => $"{x.AttributeType} {x.Value?.Length ?? 0} bytes"));

        internal void GotStunResponse(STUNMessage stunResponse, IPEndPoint remoteEndPoint)
        {
            bool retry = false;
            var msgType = stunResponse.Header.MessageClass;
            if (msgType == STUNClassTypesEnum.ErrorResponse)
            {
                if (stunResponse.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode))
                {
                    var errCodeAttribute =
                        stunResponse.Attributes.First(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode) as
                            STUNErrorCodeAttribute;
                    if (errCodeAttribute.ErrorCode == IceServer.STUN_UNAUTHORISED_ERROR_CODE ||
                        errCodeAttribute.ErrorCode == IceServer.STUN_STALE_NONCE_ERROR_CODE)
                    {
                        if (LocalCandidate.IceServer == null)
                        {
                            logger.LogWarning("A STUN error response was received on an ICE candidate without a corresponding ICE server, ignoring.");
                        }
                        else
                        {
                            LocalCandidate.IceServer.SetAuthenticationFields(stunResponse);
                            LocalCandidate.IceServer.GenerateNewTransactionID();
                            retry = true;
                        }
                    }
                }

            }

            if (stunResponse.Header.MessageType == STUNMessageTypesEnum.RefreshSuccessResponse)
            {
                var lifetime = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Lifetime);

                if (lifetime != null)
                {
                    LocalCandidate.IceServer.TurnTimeToExpiry = Clock() +
                                                               TimeSpan.FromSeconds(BinaryPrimitives.ReadUInt32BigEndian(lifetime.Value));
                }
            }
            else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.RefreshErrorResponse)
            {
                logger.LogError("Cannot refresh TURN allocation");
            }
            else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.BindingSuccessResponse)
            {
                LastResponseAt = Clock();
                ResponsesReceived++;

                if (LastCheckSentAt != DateTime.MinValue && stunResponse.Header.TransactionId != null &&
                    Encoding.ASCII.GetString(stunResponse.Header.TransactionId) == RequestTransactionID)
                {
                    RoundTripTime = LastResponseAt - LastCheckSentAt;
                }

                if (Nominated)
                {
                    // If the candidate has been nominated then this is a response to a periodic
                    // check to whether the connection is still available. Each such check is sent with a
                    // transaction ID of its own, so none is made ready for the next one here.
                    LastConnectedResponseAt = Clock();
                }
                else
                {
                    State = ChecklistEntryState.Succeeded;
                    ChecksSent = 0;
                    //LastCheckSentAt = DateTime.MinValue;
                }
            }
            else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.BindingErrorResponse)
            {
                if (IsRoleConflictResponse(stunResponse))
                {
                    // RFC 8445 Section 7.2.5.1: a role conflict isn't a failure. The agent switches role,
                    // which RtpIceChannel does, and checks the pair again with the new one.
                    logger.LogDebug("ICE RTP channel a STUN binding role conflict response was received from {RemoteEndPoint}, checking {RemoteCandidate} again.",
                        remoteEndPoint, RemoteCandidate?.ToShortString());
                    CheckAgainAfterRoleConflict();
                }
                else
                {
                    var errCodeAttribute = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;
                    logger.LogWarning("ICE RTP channel a STUN binding error response {ErrorCode} {ReasonPhrase} was received from {RemoteEndPoint}.",
                        errCodeAttribute?.ErrorCode, errCodeAttribute?.ReasonPhrase, remoteEndPoint);
                    logger.LogWarning("ICE RTP channel check list entry set to failed: {RemoteCandidate}.", RemoteCandidate);
                    State = ChecklistEntryState.Failed;
                }
            }
            else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.CreatePermissionSuccessResponse)
            {
                logger.LogDebug("A TURN Create Permission success response was received from {RemoteEndPoint} (TxID: {TransactionId}).", remoteEndPoint, Encoding.ASCII.GetString(stunResponse.Header.TransactionId));
                TurnPermissionsRequestSent = 1;
                TurnPermissionsResponseAt = Clock();

                //After creating permission we need to return InProgressState to Waiting to send request again
                if (State == ChecklistEntryState.InProgress)
                {
                    State = ChecklistEntryState.Waiting;
                    //Clear CheckSentAt Time to force send it again
                    FirstCheckSentAt = DateTime.MinValue;
                }
            }
            else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.CreatePermissionErrorResponse)
            {
                var errCodeAttribute = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;

                if (retry)
                {
                    // A 401 Unauthorized / 438 Stale Nonce challenge: the authentication fields were
                    // refreshed above. Leave TurnPermissionsResponseAt unset and the State unchanged
                    // so the permission is re-sent with the new nonce (a fresh transaction ID is
                    // generated on the re-send). The re-send is bounded by MAX_REQUESTS, see
                    // RtpIceChannel, so it cannot loop forever.
                    logger.LogDebug("ICE RTP channel re-sending TURN Create Permission after auth challenge {ErrorCode} from {RemoteEndPoint} for peer {Peer}.",
                        errCodeAttribute?.ErrorCode, remoteEndPoint, RemoteCandidate?.DestinationEndPoint);
                }
                else
                {
                    // A non-auth error is terminal for this candidate pair. When a TURN server at a public
                    // address refuses a peer at a private, loopback or link-local address, that's expected:
                    // a public relay can't reach such a peer (Cloudflare refuses them), so the pair could never
                    // have worked, and ICE goes on with the others. Every ICE agent that pairs its relay
                    // candidate with the other end's host candidates gets this, so it's only noted at debug.
                    // Any other refusal is a warning.
                    var peer = RemoteCandidate?.DestinationEndPoint;
                    string error = errCodeAttribute != null
                        ? $"{errCodeAttribute.ErrorCode} {errCodeAttribute.ReasonPhrase}"
                        : $"with no ERROR-CODE (attributes: {DescribeAttributes(stunResponse)})";

                    if (IsPrivatePeerOfPublicRelay(remoteEndPoint?.Address, peer?.Address))
                    {
                        logger.LogDebug("ICE RTP channel TURN server {RemoteEndPoint} refused a permission for private peer {Peer} ({Error}): a public relay can't reach it, so the candidate pair is failed.",
                            remoteEndPoint, peer, error);
                    }
                    else if (errCodeAttribute != null)
                    {
                        logger.LogWarning("ICE RTP channel TURN Create Permission error response {ErrorCode} {ReasonPhrase} was received from {RemoteEndPoint} for peer {Peer}.",
                            errCodeAttribute.ErrorCode, errCodeAttribute.ReasonPhrase, remoteEndPoint, peer);
                    }
                    else
                    {
                        // RFC 8489 section 6.3.4: an error response carries an ERROR-CODE. Say what it did carry.
                        logger.LogWarning("ICE RTP channel TURN Create Permission error response {Error} was received from {RemoteEndPoint} for peer {Peer}.",
                            error, remoteEndPoint, peer);
                    }
                    TurnPermissionsResponseAt = Clock();
                    TurnPermissionError = error;
                    State = ChecklistEntryState.Failed;
                }
            }
            else
            {
                logger.LogWarning("ICE RTP channel received an unexpected STUN response {MessageType} from {RemoteEndPoint}.", stunResponse.Header.MessageType, remoteEndPoint);
            }
        }
    }
}
