//-----------------------------------------------------------------------------
// Filename: RtpIceChannelRoleConflictUnitTest.cs
//
// Description: Tests for ICE role conflicts in RtpIceChannel (RFC 8445 Sections
// 7.2.5.1 and 7.3.1.1): both agents claiming the same role, as after an ICE
// restart with a peer that determines the roles again (libwebrtc's
// redetermine_role_on_ice_restart). A 487 Role Conflict answer to a check
// switches the channel's role and the pair is checked again, rather than
// failed, and a binding request claiming the channel's role is resolved by
// the tiebreakers.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 12 Dec 2026  Claude          Created.
// 21 Dec 2026  Claude          Checks found by the role they claim, not their order; late answers.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelRoleConflictUnitTest
    {
        private const string PEER_USER = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelRoleConflictUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The remote peer keeps the role the channel starts with and answers each check claiming it with a
        /// 487 Role Conflict (RFC 8445 Section 7.3.1.1). The channel takes the other role, changes its
        /// tiebreaker, and checks the pair again claiming the new role (RFC 8445 Section 7.2.5.1). The pair
        /// isn't failed, and the channel connects in its new role: nominating the pair itself once
        /// controlling, taking the peer's nomination once controlled.
        /// </summary>
        /// <remarks>
        /// With the first answer lost, the check is sent again after the retransmission timeout (RTO),
        /// still claiming the old role, and that one gets the 487. A slow machine does the same when the
        /// 487 takes longer than the RTO to be handled: the checks after the first aren't all ones sent
        /// after the switch.
        /// </remarks>
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public async Task RoleConflictResponseSwitchesRoleAndChecksAgain(bool controlling, bool firstAnswerLost)
        {
            logger.LogDebug("--> {MethodName} controlling {Controlling} first answer lost {Lost}",
                TestHelper.GetCurrentMethodName(), controlling, firstAnswerLost);

            var channel = NewChannel(controlling);
            using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            peer.Answer = check => FakeIcePeer.ClaimedRole(check) == controlling ? 487 : 0;
            int checks = 0;
            peer.AnswerDelay = (_, _) => firstAnswerLost && Interlocked.Increment(ref checks) == 1 ? -1 : 0;
            try
            {
                channel.AddRemoteCandidate(peer.Candidate());

                await WaitFor(() => channel.IsController == !controlling, "the role switched");
                await WaitFor(() => peer.Checks.Any(x => FakeIcePeer.ClaimedRole(x) == !controlling), "the pair checked again in the new role");

                var sent = peer.Checks.ToArray();
                ulong firstTiebreaker = FakeIcePeer.Tiebreaker(sent[0]);
                Assert.Equal(controlling, FakeIcePeer.ClaimedRole(sent[0]));
                Assert.NotEqual(firstTiebreaker, channel.IceTiebreaker);
                if (firstAnswerLost)
                {
                    // Sent again before the role conflict was known.
                    Assert.Equal(controlling, FakeIcePeer.ClaimedRole(sent[1]));
                    Assert.Equal(firstTiebreaker, FakeIcePeer.Tiebreaker(sent[1]));
                }
                AssertEachRoleClaimedWithItsTiebreaker(sent, controlling, firstTiebreaker);

                if (controlling)
                {
                    // Controlled now, the channel waits for the peer to nominate.
                    await WaitFor(() => EntryFor(channel, peer)?.State == ChecklistEntryState.Succeeded, "the pair checked");
                    Assert.Equal(0, peer.NominationsReceived);
                    Assert.NotEqual(RTCIceConnectionState.connected, channel.IceConnectionState);

                    var answer = await peer.SendRequest(claimControlling: true, tiebreaker: 1, useCandidate: true);
                    Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, answer.Header.MessageType);
                }
                else
                {
                    // Controlling now, the channel nominates the pair itself.
                    await WaitFor(() => peer.NominationsReceived > 0, "a nomination from the channel");
                }

                await WaitFor(() => IsConnectedTo(channel, peer), "connected");
                Assert.DoesNotContain(channel.GetChecklistSnapshot(), x => x.State == ChecklistEntryState.Failed);
                AssertEachRoleClaimedWithItsTiebreaker(peer.Checks.ToArray(), controlling, firstTiebreaker);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// The remote peer answers the channel's nomination, a check with USE-CANDIDATE, with a 487. The
        /// channel becomes controlled, the nomination is withdrawn and the pair is checked again. The
        /// channel connects when the peer, controlling, nominates.
        /// </summary>
        /// <remarks>
        /// With the answer to the first check late, the check is sent again after the retransmission timeout
        /// (RTO) and that one's answer leads to the nomination. The late answer arrives after the nomination
        /// went out and before its 487. It answers a check without USE-CANDIDATE, so it doesn't complete the
        /// nomination (RFC 8445 Section 7.2.5.3.4): the 487 withdraws a nomination that never took effect.
        /// </remarks>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RoleConflictResponseToANominationWithdrawsIt(bool firstAnswerLate)
        {
            logger.LogDebug("--> {MethodName} first answer late {Late}", TestHelper.GetCurrentMethodName(), firstAnswerLate);

            var channel = NewChannel(controlling: true);
            using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            int nominations = 0;
            peer.Answer = check => IsNomination(check) && Interlocked.Increment(ref nominations) == 1 ? 487 : 0;
            int checks = 0;
            // Late, the first check and the nomination are answered by the test.
            peer.AnswerDelay = (check, _) =>
                firstAnswerLate && (Interlocked.Increment(ref checks) == 1 || IsNomination(check)) ? -1 : 0;
            try
            {
                channel.AddRemoteCandidate(peer.Candidate());

                if (firstAnswerLate)
                {
                    await WaitFor(() => peer.NominationsReceived > 0, "a nomination from the channel");
                    var sent = peer.Checks.ToArray();
                    var from = peer.CheckSources.ToArray();

                    peer.AnswerCheck(sent[0], from[0], 0);
                    await WaitFor(() => EntryFor(channel, peer).ResponsesReceived >= 2, "the late answer");
                    Assert.NotEqual(RTCIceConnectionState.connected, channel.IceConnectionState);

                    int nomination = Array.FindIndex(sent, IsNomination);
                    peer.AnswerCheck(sent[nomination], from[nomination], 487);
                }

                await WaitFor(() => !channel.IsController, "the role switched");
                await WaitFor(() => EntryFor(channel, peer)?.State == ChecklistEntryState.Succeeded, "the pair checked again");

                Assert.False(EntryFor(channel, peer).Nominated);
                Assert.NotEqual(RTCIceConnectionState.connected, channel.IceConnectionState);
                Assert.Equal(1, peer.NominationsReceived);

                await peer.SendRequest(claimControlling: true, tiebreaker: 1, useCandidate: true);

                await WaitFor(() => IsConnectedTo(channel, peer), "connected on the peer's nomination");
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A binding request claiming the channel's own role (RFC 8445 Section 7.3.1.1). With the larger
        /// tiebreaker the channel keeps its role and answers 487, authenticated with its password, and the
        /// request goes no further. With the smaller one it takes the other role and answers the request.
        /// </summary>
        [Theory]
        [InlineData(true, false)]
        [InlineData(true, true)]
        [InlineData(false, false)]
        [InlineData(false, true)]
        public async Task ConflictingRequestIsResolvedByTiebreaker(bool controlling, bool remoteTiebreakerLarger)
        {
            logger.LogDebug("--> {MethodName} controlling {Controlling} remote tiebreaker larger {Larger}",
                TestHelper.GetCurrentMethodName(), controlling, remoteTiebreakerLarger);

            var channel = NewChannel(controlling);
            using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            try
            {
                ulong remoteTiebreaker = remoteTiebreakerLarger ? ulong.MaxValue : 0;
                Assert.True(channel.IceTiebreaker != ulong.MaxValue, "The channel's random tiebreaker is the largest possible.");

                var answer = await peer.SendRequest(claimControlling: controlling, tiebreaker: remoteTiebreaker);

                // The larger tiebreaker keeps its role, in either role.
                if (remoteTiebreakerLarger == controlling)
                {
                    // The channel controlling and the remote's larger, or the channel controlled and its own larger.
                    Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, answer.Header.MessageType);
                    Assert.Equal(!controlling, channel.IsController);
                    Assert.NotNull(EntryFor(channel, peer));
                }
                else
                {
                    Assert.Equal(STUNMessageTypesEnum.BindingErrorResponse, answer.Header.MessageType);
                    Assert.Equal(487, FakeIcePeer.ErrorCode(answer));
                    Assert.True(answer.CheckIntegrity(Encoding.UTF8.GetBytes(channel.LocalIcePassword)), "The 487 isn't authenticated.");
                    Assert.Equal(controlling, channel.IsController);
                    Assert.Null(EntryFor(channel, peer));
                }
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A switch of role works out the pair priorities again (RFC 8445 Section 6.1.2.3), as they
        /// depend on which agent is controlling.
        /// </summary>
        [Fact]
        public async Task RoleSwitchRecomputesPairPriorities()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: true);
            using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            peer.Answer = check => FakeIcePeer.ClaimedRole(check) == true ? 487 : 0;
            try
            {
                channel.AddRemoteCandidate(peer.Candidate());

                await WaitFor(() => !channel.IsController, "the role switched");

                var entry = EntryFor(channel, peer);
                Assert.False(entry.IsLocalController);
                Assert.Equal(new ChecklistEntry(entry.LocalCandidate, entry.RemoteCandidate, false).Priority, entry.Priority);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        private static RtpIceChannel NewChannel(bool controlling)
        {
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            channel.IsController = controlling;
            channel.SetRemoteCredentials(PEER_USER, PEER_PASSWORD);
            channel.StartGathering();
            return channel;
        }

        /// <summary>The channel's checklist entry for the peer's socket, from a copy of the checklist.</summary>
        private static ChecklistEntry EntryFor(RtpIceChannel channel, FakeIcePeer peer) =>
            channel._checklist.GetEntries().FirstOrDefault(x => x?.RemoteCandidate.DestinationEndPoint?.Port == peer.Port);

        private static bool IsConnectedTo(RtpIceChannel channel, FakeIcePeer peer) =>
            channel.IceConnectionState == RTCIceConnectionState.connected &&
            channel.NominatedEntry?.RemoteCandidate.DestinationEndPoint?.Port == peer.Port;

        private static bool IsNomination(STUNMessage check) =>
            check.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.UseCandidate);

        /// <summary>
        /// Each check claims the role it was sent in with that role's tiebreaker: the first role with the
        /// first tiebreaker, the role a 487 left the channel in with a tiebreaker changed for it (RFC 8445
        /// Section 7.2.5.1). A check that mixes them went out partway through the switch.
        /// </summary>
        private static void AssertEachRoleClaimedWithItsTiebreaker(STUNMessage[] checks, bool firstRole, ulong firstTiebreaker)
        {
            foreach (var check in checks)
            {
                bool beforeTheSwitch = FakeIcePeer.Tiebreaker(check) == firstTiebreaker;
                Assert.Equal(beforeTheSwitch ? firstRole : !firstRole, FakeIcePeer.ClaimedRole(check));
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 5)
        {
            var until = DateTime.Now.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.Now > until)
                {
                    throw new TimeoutException($"Not {what} within {seconds} s.");
                }
                await Task.Delay(20);
            }
        }
    }
}
