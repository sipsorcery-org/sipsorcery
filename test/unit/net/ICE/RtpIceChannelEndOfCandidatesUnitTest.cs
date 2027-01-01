//-----------------------------------------------------------------------------
// Filename: RtpIceChannelEndOfCandidatesUnitTest.cs
//
// Description: Tests that RtpIceChannel, a Trickle ICE agent, keeps a checklist
// whose pairs have all failed running while the remote peer may still give it
// candidates (RFC 8838 Section 8): until its end-of-candidates indication, and
// until the candidates it gave have been paired, an mDNS name being resolved
// for instance. A check from a new remote address in that time still connects.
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
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelEndOfCandidatesUnitTest
    {
        private const string PEER_USER = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";

        /// <summary>
        /// Long enough for the checklist to be processed many times over (every Ta, 50 ms).
        /// </summary>
        private const int SETTLE_MILLISECONDS = 500;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelEndOfCandidatesUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The only pair fails, its check answered with an error. The channel keeps checking until the
        /// remote peer's end-of-candidates indication, then fails.
        /// </summary>
        [Fact]
        public async Task FailedChecklistWaitsForEndOfCandidates()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: true);
            using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            peer.Answer = _ => 400;
            try
            {
                channel.AddRemoteCandidate(peer.Candidate());

                await WaitFor(() => channel._checklist.GetEntries().Any(x => x?.State == ChecklistEntryState.Failed), "the pair failed");
                await Task.Delay(SETTLE_MILLISECONDS);

                Assert.Equal(RTCIceConnectionState.checking, channel.IceConnectionState);
                Assert.Equal(ChecklistState.Running, channel._checklist.State);

                channel.SetRemoteEndOfCandidates(null);

                await WaitFor(() => channel.IceConnectionState == RTCIceConnectionState.failed, "failed after end-of-candidates");
                Assert.Equal(ChecklistState.Failed, channel._checklist.State);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// Every pair has failed and the remote peer's check then arrives from an address it never gave
        /// as a candidate, as Safari's from the port it gathered for an ICE restart did. The channel was
        /// still checking, so it learns the peer reflexive candidate and connects.
        /// </summary>
        [Fact]
        public async Task CheckAfterEveryPairFailedStillConnects()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            using var failing = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            using var later = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            failing.Answer = _ => 400;
            try
            {
                channel.AddRemoteCandidate(failing.Candidate());

                await WaitFor(() => channel._checklist.GetEntries().Any(x => x?.State == ChecklistEntryState.Failed), "the pair failed");
                await Task.Delay(SETTLE_MILLISECONDS);
                Assert.Equal(RTCIceConnectionState.checking, channel.IceConnectionState);

                var answer = await later.SendRequest(claimControlling: true, tiebreaker: 1, useCandidate: true);

                Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, answer.Header.MessageType);
                await WaitFor(() => channel.IceConnectionState == RTCIceConnectionState.connected &&
                    channel.NominatedEntry?.RemoteCandidate.DestinationEndPoint?.Port == later.Port, "connected over the later address");
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// With the end-of-candidates indication in, a remote candidate is still being resolved (an mDNS
        /// name) when every pair has failed. The channel waits for it, pairs it once resolved, and connects.
        /// </summary>
        [Fact]
        public async Task FailedChecklistWaitsForCandidatesBeingResolved()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: true);
            using var failing = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            using var resolved = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
            failing.Answer = _ => 400;

            var resolving = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resolution = new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.MdnsGetAddresses = name =>
            {
                resolving.TrySetResult(true);
                return resolution.Task;
            };
            try
            {
                channel.AddRemoteCandidate(failing.Candidate());
                channel.AddRemoteCandidate(RTCIceCandidate.Parse(
                    $"candidate:1 1 udp 2113937151 0a8f1f5c-5c7c-4e21-9f0e-2b6c2a6f0f11.local {resolved.Port} typ host generation 0"));
                channel.SetRemoteEndOfCandidates(null);

                Assert.True(await Task.WhenAny(resolving.Task, Task.Delay(5000)) == resolving.Task, "The mDNS name wasn't looked up within 5 s.");
                await WaitFor(() => channel._checklist.GetEntries().Any(x => x?.State == ChecklistEntryState.Failed), "the first pair failed");
                await Task.Delay(SETTLE_MILLISECONDS);

                Assert.Equal(RTCIceConnectionState.checking, channel.IceConnectionState);

                resolution.SetResult(new[] { IPAddress.Loopback });

                await WaitFor(() => channel.IceConnectionState == RTCIceConnectionState.connected &&
                    channel.NominatedEntry?.RemoteCandidate.DestinationEndPoint?.Port == resolved.Port, "connected over the resolved candidate");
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
            Assert.Equal(RTCIceGatheringState.complete, channel.IceGatheringState);
            return channel;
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
