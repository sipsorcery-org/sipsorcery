//-----------------------------------------------------------------------------
// Filename: RtpIceChannel.TransportReplacement.cs
//
// Description: Connects to a remote peer again that has replaced its ICE agent
// without an ICE restart, as a browser does when the m-line its transport
// belongs to is stopped (see RTCPeerConnection.TransportReplacement.cs).
//
// History:
// 24 Dec 2026	Claude Code - Opus 5.6	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Net
{
    public partial class RtpIceChannel
    {
        /// <summary>
        /// How long packets from the remote peer's replaced transport are ignored for. It's closed, or about to be once
        /// our answer reaches the remote peer. Not for good, as the new one could be given the same port.
        /// </summary>
        private const int REPLACED_TRANSPORT_IGNORED_MS = 3000;

        /// <summary>
        /// The remote candidates known before the remote peer could replace its transport, so the replaced one's.
        /// Null until <see cref="ExpectReplacedRemoteTransport"/>. Guarded by <see cref="_checklistLock"/>.
        /// </summary>
        private HashSet<RTCIceCandidate> _replacedRemoteCandidates;

        /// <summary>The remote username fragment at the time. Another since is an ICE restart.</summary>
        private string _replacedRemoteIceUser;

        /// <summary>The replaced transport's end points, while packets from them are ignored. Read for each packet.</summary>
        private volatile HashSet<IPEndPoint> _ignoredRemoteEndPoints;
        private DateTime _ignoreRemoteEndPointsUntil;

        /// <summary>
        /// The remote peer may be about to replace its transport: candidates from here on may be the new one's. Its
        /// earlier end-of-candidates was the old one's, and would have them ignored.
        /// </summary>
        internal void ExpectReplacedRemoteTransport()
        {
            lock (_checklistLock)
            {
                _replacedRemoteCandidates = new HashSet<RTCIceCandidate>(_remoteCandidates);
                _replacedRemoteIceUser = RemoteIceUser;
            }

            _remoteEndOfCandidates = false;
        }

        /// <summary>
        /// Adds the remote candidates known by now to those of the transport about to be replaced, unless the remote
        /// peer has restarted ICE: then they're the new one's.
        /// </summary>
        internal void ExpectReplacedRemoteCandidates()
        {
            lock (_checklistLock)
            {
                if (RemoteIceUser == _replacedRemoteIceUser)
                {
                    _replacedRemoteCandidates?.UnionWith(_remoteCandidates);
                }
            }
        }

        /// <summary>
        /// Finds the remote peer's new transport. It has the ICE credentials of the one it replaced, unless the remote
        /// peer restarted ICE as well, and then the restart's checks find it. Without a restart there's a new checklist,
        /// with the candidates that came since <see cref="ExpectReplacedRemoteTransport"/>, and the remote peer's own
        /// checks add peer reflexive ones. The local candidates are kept.
        /// </summary>
        /// <returns>True if the pair in use is with the new transport already. If not, the change of ICE connection
        /// state says when one is.</returns>
        internal bool FollowReplacedRemoteTransport()
        {
            List<RTCIceCandidate> candidates;
            ChecklistEntry nominated;

            lock (_checklistLock)
            {
                if (_replacedRemoteCandidates == null)
                {
                    return false;
                }

                var endPoints = new HashSet<IPEndPoint>(_replacedRemoteCandidates
                    .Where(x => x.DestinationEndPoint != null).Select(x => NormaliseIPv4Mapped(x.DestinationEndPoint)));
                _ignoreRemoteEndPointsUntil = UtcNow.AddMilliseconds(REPLACED_TRANSPORT_IGNORED_MS);
                _ignoredRemoteEndPoints = endPoints;

                if (IceConnectionState == RTCIceConnectionState.connected && !IsNominationPending &&
                    !IsOfReplacedTransport(NominatedEntry.RemoteCandidate))
                {
                    return true;
                }

                if (IceConnectionState == RTCIceConnectionState.@new ||
                    (IceConnectionState == RTCIceConnectionState.checking && RemoteIceUser != _replacedRemoteIceUser))
                {
                    logger.LogDebug("RTP ICE Channel leaving the ICE restart under way to find the remote peer's new transport.");
                    return false;
                }

                candidates = _remoteCandidates
                    .Where(x => !_previousGenerationRemoteCandidates.Contains(x) && !IsOfReplacedTransport(x)).ToList();

                // The remote peer may have nominated a pair with its new transport by now, and needn't do it again.
                nominated = _checklist.Where(x => x.RemoteNominated && candidates.Contains(x.RemoteCandidate))
                    .OrderByDescending(x => x.Priority).FirstOrDefault();
            }

            logger.LogDebug("RTP ICE Channel checking for the remote peer's new transport.");

            bool endOfCandidates = _remoteEndOfCandidates;
            ResetChecklist();

            lock (_checklistLock)
            {
                _previousGenerationRemoteCandidates.ExceptWith(candidates);

                if (nominated != null)
                {
                    _checklist.Add(nominated);
                }
            }

            foreach (var candidate in candidates)
            {
                _pendingRemoteCandidates.Enqueue(candidate);
            }

            _remoteEndOfCandidates = endOfCandidates;
            StartChecksAgain();

            if (nominated != null)
            {
                SetNominatedEntry(nominated);
            }

            return false;
        }

        /// <summary>
        /// Whether a packet is from the transport the remote peer has just replaced. What it has left to say is for
        /// nobody: its DTLS association has ended, and a pair with it mustn't be nominated again.
        /// </summary>
        internal bool IsFromReplacedRemoteTransport(IPEndPoint remoteEP)
        {
            var endPoints = _ignoredRemoteEndPoints;

            if (endPoints == null || remoteEP == null)
            {
                return false;
            }
            else if (UtcNow > _ignoreRemoteEndPointsUntil)
            {
                _ignoredRemoteEndPoints = null;
                return false;
            }

            return endPoints.Contains(NormaliseIPv4Mapped(RemoteEndpointTranslator?.Invoke(remoteEP) ?? remoteEP));
        }

        /// <summary>
        /// Whether a remote candidate is one of the replaced transport's, or one of those repeated, as a later description
        /// can have them. The caller holds <see cref="_checklistLock"/>.
        /// </summary>
        private bool IsOfReplacedTransport(RTCIceCandidate candidate) =>
            _replacedRemoteCandidates.Any(x => ReferenceEquals(x, candidate) ||
                (x.protocol == candidate.protocol && x.port == candidate.port &&
                    (x.address == candidate.address || (x.DestinationEndPoint != null && x.DestinationEndPoint.Equals(candidate.DestinationEndPoint)))));
    }
}
