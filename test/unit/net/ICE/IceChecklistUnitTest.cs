//-----------------------------------------------------------------------------
// Filename: IceChecklistUnitTest.cs
//
// Description: Tests for the ICE checklist, and the choice of the pair to
// nominate from it, with no sockets.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 01 Jan 2027  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class IceChecklistUnitTest
    {
        private readonly Microsoft.Extensions.Logging.ILogger logger;

        private readonly IceRemoteCandidates _remote = new IceRemoteCandidates(RTCIceComponent.rtp, null);
        private readonly IceChecklist _checklist;
        private readonly IceNomination _nomination;

        private DateTime _now = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private Func<string, Task<IPAddress[]>> _resolver;

        public IceChecklistUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
            _checklist = new IceChecklist(Candidate(1, RTCIceCandidateType.host), _remote, (_, _) => true, () => _resolver, () => _now);
            _nomination = new IceNomination(_checklist, () => _now);
        }

        /// <summary>
        /// A remote candidate has one direct pair, and one with the relay candidate of each TURN server (RFC 8445
        /// Section 6.1.2.4). Paired again, it has no more, and the pairs are in priority order.
        /// </summary>
        [Fact]
        public async Task ACandidateIsPairedOnceWithEachRelay()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var locals = new[] { Relay(2), _checklist.LocalCandidate, Relay(3) };
            await _checklist.PairAsync(Candidate(10, RTCIceCandidateType.host), locals);
            await _checklist.PairAsync(Candidate(10, RTCIceCandidateType.host), locals);

            var entries = _checklist.GetEntries();
            Assert.Equal(3, entries.Count);
            Assert.Same(_checklist.LocalCandidate, entries[0].LocalCandidate);
            Assert.Equal(entries.OrderByDescending(x => x.Priority).Select(x => x.Priority), entries.Select(x => x.Priority));
        }

        /// <summary>
        /// The pairs have all failed and the remote peer has sent its end-of-candidates, but one candidate's name
        /// is still being looked up, so the checklist goes on until it has been paired (RFC 8838 Section 8).
        /// </summary>
        [Fact]
        public async Task TheChecklistIsNotFailedWhileACandidateIsBeingPaired()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var lookup = new TaskCompletionSource<IPAddress[]>();
            _resolver = _ => lookup.Task;

            _checklist.Start();
            await _checklist.PairAsync(Candidate(10, RTCIceCandidateType.host), _checklist.LocalCandidate);
            _checklist.GetEntries().Single().State = ChecklistEntryState.Failed;
            var pairing = _checklist.PairAsync(MdnsCandidate(11), _checklist.LocalCandidate);
            _remote.SetEndOfCandidates(null);

            Assert.False(_checklist.TryFail(true));

            lookup.SetResult(new[] { IPAddress.Loopback });
            await pairing;

            Assert.False(_checklist.TryFail(true));
            Assert.Equal(ChecklistState.Running, _checklist.State);

            _checklist.FindWaiting().State = ChecklistEntryState.Failed;

            Assert.False(_checklist.TryFail(false));
            Assert.True(_checklist.TryFail(true));
            Assert.Equal(ChecklistState.Failed, _checklist.State);
        }

        /// <summary>
        /// With no pairs at all the checklist goes on until the failed timeout, as the remote peer's checks can
        /// still bring one.
        /// </summary>
        [Fact]
        public void AnEmptyChecklistFailsAtTheTimeout()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            _checklist.Start();
            _remote.SetEndOfCandidates(null);

            _now = _now.AddSeconds(RtpIceChannel.FAILED_TIMEOUT_PERIOD);
            Assert.False(_checklist.TryFail(true));

            _now = _now.AddSeconds(1);
            Assert.True(_checklist.TryFail(true));

            // A restart's checks haven't started until the remote peer's credentials for it are set.
            _checklist.Reset();
            Assert.False(_checklist.TryFail(true));
        }

        /// <summary>
        /// A candidate whose name is still being looked up when ICE restarts is from before the restart, so it
        /// isn't paired (RFC 8445 Section 9).
        /// </summary>
        [Fact]
        public async Task ACandidateResolvedAfterARestartIsNotPaired()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var lookup = new TaskCompletionSource<IPAddress[]>();
            _resolver = _ => lookup.Task;

            var candidate = MdnsCandidate(10);
            _remote.Add(candidate);
            Assert.True(_remote.TryTakePending(out _));
            var pairing = _checklist.PairAsync(candidate, _checklist.LocalCandidate);

            _checklist.Reset();
            lookup.SetResult(new[] { IPAddress.Loopback });
            await pairing;

            Assert.Empty(_checklist.GetEntries());
        }

        /// <summary>
        /// A relayed pair that succeeds first is held while a better relayed one is still being checked, for
        /// <see cref="RtpIceChannel.RELAYED_NOMINATION_WAIT_MS"/>. Once one is nominated no other is.
        /// </summary>
        [Fact]
        public async Task ARelayedPairIsHeldForABetterOne()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            _checklist.IsController = true;
            await _checklist.PairAsync(Candidate(10, RTCIceCandidateType.host), Relay(2));
            await _checklist.PairAsync(Candidate(11, RTCIceCandidateType.relay), Relay(2));
            var entries = _checklist.GetEntries();
            Assert.True(entries[0].Priority > entries[1].Priority);

            entries[1].State = ChecklistEntryState.Succeeded;
            Assert.Null(_nomination.Choose(entries[1]));
            Assert.True(_nomination.IsHeld);

            _now = _now.AddMilliseconds(RtpIceChannel.RELAYED_NOMINATION_WAIT_MS - 1);
            Assert.Null(_nomination.Choose(null));

            _now = _now.AddMilliseconds(1);
            Assert.Same(entries[1], _nomination.Choose(null));
            Assert.True(entries[1].Nominated);

            entries[0].State = ChecklistEntryState.Succeeded;
            Assert.Null(_nomination.Choose(entries[0]));
        }

        /// <summary>
        /// Taking the controlled role withdraws a nomination of ours still in progress, but not the pair in use's.
        /// </summary>
        [Fact]
        public async Task TheControlledRoleWithdrawsANominationInProgress()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            _checklist.IsController = true;
            await _checklist.PairAsync(Candidate(10, RTCIceCandidateType.host), _checklist.LocalCandidate);
            await _checklist.PairAsync(Candidate(11, RTCIceCandidateType.host), _checklist.LocalCandidate);
            var entries = _checklist.GetEntries();
            entries.ForEach(x => x.Nominated = true);
            _checklist.Complete(entries[0]);

            Assert.True(_checklist.TakeRole(false));
            Assert.False(_checklist.TakeRole(false));

            Assert.True(entries[0].Nominated);
            Assert.False(entries[1].Nominated);
            Assert.All(entries, x => Assert.False(x.IsLocalController));
        }

        private static RTCIceCandidate Candidate(ushort port, RTCIceCandidateType type)
        {
            var candidate = new RTCIceCandidate(RTCIceProtocol.udp, IPAddress.Loopback, port, type);
            candidate.SetDestinationEndPoint(new IPEndPoint(IPAddress.Loopback, port));
            return candidate;
        }

        private static RTCIceCandidate MdnsCandidate(ushort port) =>
            new RTCIceCandidate(new RTCIceCandidateInit { candidate = $"candidate:1 1 udp 2113937151 host.local {port} typ host generation 0" });

        private static RTCIceCandidate Relay(ushort port)
        {
            var candidate = Candidate(port, RTCIceCandidateType.relay);
            STUNUri.TryParse($"turn:127.0.0.1:{port}", out var uri);
            candidate.IceServer = new IceServer(uri, 0, "user", "password");
            return candidate;
        }
    }
}
