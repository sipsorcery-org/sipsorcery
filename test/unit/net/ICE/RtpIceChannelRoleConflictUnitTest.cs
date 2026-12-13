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
        /// The remote peer answers the channel's first check with a 487 Role Conflict. The channel takes
        /// the other role, changes its tiebreaker, and checks the pair again claiming the new role
        /// (RFC 8445 Section 7.2.5.1). The pair isn't failed, and the channel connects in its new role:
        /// nominating the pair itself once controlling, taking the peer's nomination once controlled.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task RoleConflictResponseSwitchesRoleAndChecksAgain(bool controlling)
        {
            logger.LogDebug("--> {MethodName} controlling {Controlling}", TestHelper.GetCurrentMethodName(), controlling);

            var channel = NewChannel(controlling);
            using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            int checks = 0;
            peer.Answer = _ => Interlocked.Increment(ref checks) == 1 ? 487 : 0;
            try
            {
                channel.AddRemoteCandidate(peer.Candidate());

                await WaitFor(() => peer.Checks.Count >= 2, "the pair checked again after the role conflict");

                Assert.Equal(!controlling, channel.IsController);
                var sent = peer.Checks.ToArray();
                Assert.Equal(controlling, FakeIcePeer.ClaimedRole(sent[0]));
                Assert.Equal(!controlling, FakeIcePeer.ClaimedRole(sent[1]));
                Assert.NotEqual(FakeIcePeer.Tiebreaker(sent[0]), FakeIcePeer.Tiebreaker(sent[1]));
                Assert.Equal(channel.IceTiebreaker, FakeIcePeer.Tiebreaker(sent[1]));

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
            }
            finally
            {
                channel.Close();
            }
        }

        /// <summary>
        /// The remote peer answers the channel's nomination, a check with USE-CANDIDATE, with a 487. The
        /// channel becomes controlled, the nomination is withdrawn and the pair is checked again. The
        /// channel connects when the peer, controlling, nominates.
        /// </summary>
        [Fact]
        public async Task RoleConflictResponseToANominationWithdrawsIt()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: true);
            using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            int nominations = 0;
            peer.Answer = check =>
                check.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.UseCandidate) &&
                Interlocked.Increment(ref nominations) == 1 ? 487 : 0;
            try
            {
                channel.AddRemoteCandidate(peer.Candidate());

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
            int checks = 0;
            peer.Answer = _ => Interlocked.Increment(ref checks) == 1 ? 487 : 0;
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
            channel._checklist.ToArray().FirstOrDefault(x => x?.RemoteCandidate.DestinationEndPoint?.Port == peer.Port);

        private static bool IsConnectedTo(RtpIceChannel channel, FakeIcePeer peer) =>
            channel.IceConnectionState == RTCIceConnectionState.connected &&
            channel.NominatedEntry?.RemoteCandidate.DestinationEndPoint?.Port == peer.Port;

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
