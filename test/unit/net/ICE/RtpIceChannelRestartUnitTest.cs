//-----------------------------------------------------------------------------
// Filename: RtpIceChannelRestartUnitTest.cs
//
// Description: Tests for ICE restarts in RtpIceChannel (RFC 8445 Section 9):
// a restart gets new local credentials, new remote credentials restart the
// connectivity checks (RFC 9429 Section 5.10, issue #1789 C13), and the pair
// in use stays nominated until the restart nominates a new one.
//
// The remote peer is played by loopback UDP sockets that send binding requests
// to the channel and answer its checks, each with a set of ICE credentials.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 09 Dec 2026  Claude          Created.
// 12 Dec 2026  Claude          A restart's checklist doesn't pair the ICE generation before it.
// 13 Dec 2026  Claude Code - Opus 5.5  A timer callback from before a restart leaves the restart's timers alone.
// 20 Dec 2026  Claude          Local credentials have the randomness RFC 8445 section 5.3 asks for.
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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelRestartUnitTest
    {
        private static readonly IceCredentials Before = new IceCredentials("peer", "peerpasswordpeerpassword");
        private static readonly IceCredentials After = new IceCredentials("prst", "restartedpasswordrestart");

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelRestartUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A restart replaces the local ufrag and password (RFC 8445 Section 9), and the candidates
        /// gathered after it carry the new ufrag.
        /// </summary>
        [Fact]
        public void RestartReplacesTheLocalCredentials()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            try
            {
                var user = channel.LocalIceUser;
                var password = channel.LocalIcePassword;

                channel.Restart();

                Assert.NotEqual(user, channel.LocalIceUser);
                Assert.NotEqual(password, channel.LocalIcePassword);
                Assert.False(string.IsNullOrEmpty(channel.LocalIceUser));
                Assert.False(string.IsNullOrEmpty(channel.LocalIcePassword));
                Assert.All(channel.Candidates, c => Assert.Equal(channel.LocalIceUser, c.usernameFragment));
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// The local ufrag and password, before and after a restart, are letters with the randomness RFC 8445
        /// section 5.3 asks for, each letter carrying log2(26) bits: at least 24 for the ufrag and 128 for the
        /// password.
        /// </summary>
        [Fact]
        public void LocalCredentialsHaveTheRandomnessRfc8445AsksFor()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    Assert.All(channel.LocalIceUser + channel.LocalIcePassword, c => Assert.InRange(c, 'A', 'Z'));
                    Assert.True(channel.LocalIceUser.Length * Math.Log(26, 2) >= 24, $"ufrag {channel.LocalIceUser}");
                    Assert.True(channel.LocalIcePassword.Length * Math.Log(26, 2) >= 128, $"password {channel.LocalIcePassword}");

                    channel.Restart();
                }
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// The remote peer restarts ICE and this end answers it: Restart, then the new remote
        /// credentials. The pair in use stays nominated meanwhile, a check with the credentials
        /// from before the restart is turned away, and the channel connects again on the pair the
        /// remote peer nominates with the new ones. Its own checks use the new remote credentials.
        /// </summary>
        [Fact]
        public async Task ControlledChannelConnectsAgainAfterARestart()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            using var first = new PeerSocket(channel, Before);
            using var second = new PeerSocket(channel, After);
            try
            {
                first.Nominate();
                await WaitFor(() => IsConnectedTo(channel, first), "connected over the first path");
                var nominated = channel.NominatedEntry;
                var oldUser = channel.LocalIceUser;
                var oldPassword = channel.LocalIcePassword;

                channel.Restart();

                Assert.NotEqual(RTCIceConnectionState.connected, channel.IceConnectionState);
                Assert.Same(nominated, channel.NominatedEntry);

                var rejected = await first.SendAndReceive(useCandidate: false, oldUser, oldPassword);
                Assert.Equal(STUNMessageTypesEnum.BindingErrorResponse, rejected.Header.MessageType);

                channel.SetRemoteCredentials(After.User, After.Password);
                Assert.Equal(RTCIceConnectionState.checking, channel.IceConnectionState);

                await WaitFor(() =>
                {
                    second.Nominate();
                    return IsConnectedTo(channel, second);
                }, "connected over the second path after the restart");

                await WaitFor(() => second.ValidChecksReceived > 0, "a check with the new remote credentials", 10);
                Assert.Equal(0, second.InvalidChecksReceived);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// New remote credentials without a Restart, as in an answer from a peer that restarted on
        /// its own: the checks start again with the new remote credentials and the local ones stay
        /// as they are, as the remote peer already has them.
        /// </summary>
        [Fact]
        public async Task NewRemoteCredentialsAloneRestartTheChecks()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            using var first = new PeerSocket(channel, Before);
            using var second = new PeerSocket(channel, After);
            try
            {
                first.Nominate();
                await WaitFor(() => IsConnectedTo(channel, first), "connected over the first path");
                var nominated = channel.NominatedEntry;
                var user = channel.LocalIceUser;
                var password = channel.LocalIcePassword;

                var states = new ConcurrentQueue<RTCIceConnectionState>();
                channel.OnIceConnectionStateChange += states.Enqueue;

                channel.SetRemoteCredentials(After.User, After.Password);

                Assert.Equal(RTCIceConnectionState.checking, channel.IceConnectionState);
                Assert.Contains(RTCIceConnectionState.checking, states);
                Assert.Equal(user, channel.LocalIceUser);
                Assert.Equal(password, channel.LocalIcePassword);
                Assert.Same(nominated, channel.NominatedEntry);

                await WaitFor(() =>
                {
                    second.Nominate();
                    return IsConnectedTo(channel, second);
                }, "connected over the second path after the restart");

                await WaitFor(() => second.ValidChecksReceived > 0, "a check with the new remote credentials", 10);
                Assert.Equal(0, second.InvalidChecksReceived);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// The same remote credentials again, as in a renegotiation that is not a restart, leave the
        /// connection as it is.
        /// </summary>
        [Fact]
        public async Task SameRemoteCredentialsDoNotRestart()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            using var first = new PeerSocket(channel, Before);
            try
            {
                first.Nominate();
                await WaitFor(() => IsConnectedTo(channel, first), "connected over the first path");
                var nominated = channel.NominatedEntry;

                channel.SetRemoteCredentials(Before.User, Before.Password);

                Assert.Equal(RTCIceConnectionState.connected, channel.IceConnectionState);
                Assert.Same(nominated, channel.NominatedEntry);
                Assert.Contains(channel.GetChecklistSnapshot(), x => x.Selected);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A controlling channel nominates a pair of its own after a restart. The nominated pair from
        /// before the restart used to stop it nominating again.
        /// </summary>
        [Fact]
        public async Task ControllingChannelNominatesAgainAfterARestart()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: true);
            using var first = new PeerSocket(channel, Before);
            using var second = new PeerSocket(channel, After);
            try
            {
                channel.AddRemoteCandidate(first.Candidate());
                await WaitFor(() => IsConnectedTo(channel, first), "connected over the first path");
                Assert.True(first.NominationsReceived > 0);

                channel.Restart();
                channel.SetRemoteCredentials(After.User, After.Password);
                channel.AddRemoteCandidate(second.Candidate());

                await WaitFor(() => IsConnectedTo(channel, second), "connected over the second path after the restart");
                Assert.True(second.NominationsReceived > 0);
                Assert.Equal(0, second.InvalidChecksReceived);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A remote username fragment from before a restart is recognised as an earlier ICE
        /// generation's. The current one, and one not seen yet, are not.
        /// </summary>
        [Fact]
        public void RemembersTheRemoteUsernameFragmentsFromBeforeARestart()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            try
            {
                channel.Restart();
                channel.SetRemoteCredentials(After.User, After.Password);

                Assert.True(channel.IsPreviousRemoteIceUser(Before.User));
                Assert.False(channel.IsPreviousRemoteIceUser(After.User));
                Assert.False(channel.IsPreviousRemoteIceUser("next"));
                Assert.False(channel.IsPreviousRemoteIceUser(null));
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// After a restart of this end, the remote peer's socket from before it checks with this end's new
        /// credentials and its own old username fragment, as libwebrtc's ports gathered before a restart do
        /// until it prunes them. Safari did so after SIPSorcery's restart, and the socket answered our
        /// check with the new credentials with a 401. It's answered, both before and after the remote
        /// peer's new credentials are set, but it isn't paired and its nomination is ignored (RFC 8445
        /// Section 9): the channel never checks that socket, and connects on the restart's own pair.
        /// </summary>
        [Fact]
        public async Task RestartDoesNotPairChecksFromBeforeIt()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            using var first = new PeerSocket(channel, Before);
            using var second = new PeerSocket(channel, After);
            try
            {
                first.Nominate();
                await WaitFor(() => IsConnectedTo(channel, first), "connected over the first path");

                channel.Restart();

                var early = await first.SendAndReceive(useCandidate: false, channel.LocalIceUser, channel.LocalIcePassword);
                Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, early.Header.MessageType);

                channel.SetRemoteCredentials(After.User, After.Password);

                var late = await first.SendAndReceive(useCandidate: true, channel.LocalIceUser, channel.LocalIcePassword);
                Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, late.Header.MessageType);

                await Task.Delay(500);

                Assert.Equal(RTCIceConnectionState.checking, channel.IceConnectionState);
                Assert.DoesNotContain(channel.GetChecklistSnapshot(), x => x.RemoteCandidate.DestinationEndPoint?.Port == first.Port);
                Assert.Equal(0, first.InvalidChecksReceived);

                await WaitFor(() =>
                {
                    second.Nominate();
                    return IsConnectedTo(channel, second);
                }, "connected over the second path after the restart");

                Assert.Equal(0, first.InvalidChecksReceived);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A candidate from before a restart whose mDNS name is still being resolved when the restart
        /// starts isn't paired once it's resolved. A candidate of the restart is.
        /// </summary>
        [Fact]
        public async Task RestartDoesNotPairCandidateResolvedAfterIt()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const int OLD_PORT = 50000;
            var channel = NewChannel(controlling: false);
            using var second = new PeerSocket(channel, After);

            var resolving = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resolution = new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.MdnsGetAddresses = name =>
            {
                resolving.TrySetResult(true);
                return resolution.Task;
            };
            try
            {
                channel.AddRemoteCandidate(RTCIceCandidate.Parse(
                    $"candidate:1 1 udp 2113937151 6f2e9a1c-2d3b-4c5d-8e7f-0a1b2c3d4e5f.local {OLD_PORT} typ host generation 0"));
                Assert.True(await Task.WhenAny(resolving.Task, Task.Delay(5000)) == resolving.Task, "The mDNS name wasn't looked up within 5 s.");

                channel.Restart();
                channel.SetRemoteCredentials(After.User, After.Password);
                channel.AddRemoteCandidate(second.Candidate());

                resolution.SetResult(new[] { IPAddress.Loopback });

                await WaitFor(() => channel.GetChecklistSnapshot().Any(x => x.RemoteCandidate.DestinationEndPoint?.Port == second.Port), "the restart's candidate paired");
                await Task.Delay(300);

                Assert.DoesNotContain(channel.GetChecklistSnapshot(), x => x.RemoteCandidate.DestinationEndPoint?.Port == OLD_PORT);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A candidate trickled with the remote username fragment a restart of this end is replacing,
        /// before the remote peer's new credentials are set, is from before the restart and isn't paired.
        /// </summary>
        [Fact]
        public async Task RestartDoesNotPairCandidatesTrickledFromBeforeIt()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            using var first = new PeerSocket(channel, Before);
            try
            {
                channel.Restart();

                var candidate = first.Candidate();
                candidate.usernameFragment = Before.User;
                channel.AddRemoteCandidate(candidate);

                channel.SetRemoteCredentials(After.User, After.Password);
                await Task.Delay(500);

                Assert.DoesNotContain(channel.GetChecklistSnapshot(), x => x.RemoteCandidate.DestinationEndPoint?.Port == first.Port);
                Assert.Equal(0, first.InvalidChecksReceived);
                Assert.True(channel.IsKnownRemoteEndPoint(new IPEndPoint(IPAddress.Loopback, first.Port)), "The candidate isn't known to the source filter.");
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// The remote peer keeps a port through a restart, as SIPSorcery does. Its check from it with the
        /// new remote credentials is of the restart's ICE generation, so it is paired, with a candidate of
        /// that generation rather than the one from before, and the channel connects on it.
        /// </summary>
        [Fact]
        public async Task RestartPairsAPortTheRemotePeerKeeps()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            var first = new PeerSocket(channel, Before);
            try
            {
                first.Nominate();
                await WaitFor(() => IsConnectedTo(channel, first), "connected over the first path");
                var nominated = channel.NominatedEntry;
                int port = first.Port;

                channel.Restart();
                channel.SetRemoteCredentials(After.User, After.Password);
                first.Dispose();

                using var kept = new PeerSocket(channel, After, port);
                await WaitFor(() =>
                {
                    kept.Nominate();
                    return IsConnectedTo(channel, kept);
                }, "connected over the kept port after the restart");

                Assert.NotSame(nominated, channel.NominatedEntry);
                Assert.NotSame(nominated.RemoteCandidate, channel.NominatedEntry.RemoteCandidate);
                await WaitFor(() => kept.ValidChecksReceived > 0, "a check with the new remote credentials", 10);
                Assert.Equal(0, kept.InvalidChecksReceived);
            }
            finally
            {
                first.Dispose();
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// The application restarts ICE from its handler for the failed state, as on a connection that's gone
        /// quiet. The connectivity check that failed the pair raises the event, and the restart's checks go on
        /// after the handler returns: the channel connects again, and checks the new pair. The check used to
        /// stop the channel's checks timer after the event, which by then was the restart's, so the restart
        /// sent no checks of its own.
        /// </summary>
        [Fact]
        public async Task RestartFromTheFailedHandlerChecksAgain()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            using var first = new PeerSocket(channel, Before);
            using var second = new PeerSocket(channel, After);
            try
            {
                first.Nominate();
                await WaitFor(() => IsConnectedTo(channel, first), "connected over the first path");

                int restarted = 0;
                channel.OnIceConnectionStateChange += state =>
                {
                    if (state == RTCIceConnectionState.failed && Interlocked.Exchange(ref restarted, 1) == 0)
                    {
                        channel.Restart();
                    }
                };

                // The remote peer goes quiet, and has been for longer than the failed timeout and through enough
                // checks, so the next look at the pair (each second once connected) fails it.
                first.Answers = false;
                for (int i = 0; i < IceConnectivityChecks.FAILED_UNANSWERED_CHECKS; i++)
                {
                    channel._checks.SendConsentCheck(channel.NominatedEntry);
                }
                var longAgo = DateTime.UtcNow.AddSeconds(-(RtpIceChannel.FAILED_TIMEOUT_PERIOD + 1));
                channel.NominatedEntry.LastConnectedResponseAt = longAgo;
                channel.NominatedEntry.LastBindingRequestReceivedAt = longAgo;

                await WaitFor(() => Volatile.Read(ref restarted) == 1, "restarted from the failed handler", 10);

                channel.SetRemoteCredentials(After.User, After.Password);

                await WaitFor(() =>
                {
                    second.Nominate();
                    return IsConnectedTo(channel, second);
                }, "connected over the second path after the restart");

                await WaitFor(() => second.ValidChecksReceived > 0, "a check with the new remote credentials", 10);
                Assert.Equal(0, second.InvalidChecksReceived);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A callback of the ICE server checks timer from before a restart found gathering complete, and stops
        /// its checks only once the restart has started its own, as when the restart comes just as the timer
        /// fires. It stops only its own timer: the restart's checks go on, and its gathering completes. It
        /// used to stop the channel's timer, which by then was the restart's, so the restart's gathering never
        /// completed, or, between the restart creating its timer and starting it, Restart threw.
        /// </summary>
        /// <remarks>
        /// The STUN server never answers, so gathering completes only once the timer has given up on it,
        /// after 5 s: the restart's timer must run for that.
        /// </remarks>
        [Fact]
        public async Task IceServerCheckFromBeforeARestartLeavesTheRestartsChecks()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var stunServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var stunPort = ((IPEndPoint)stunServer.Client.LocalEndPoint).Port;
            var iceServers = new List<RTCIceServer> { new RTCIceServer { urls = $"stun:127.0.0.1:{stunPort}" } };

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, iceServers, RTCIceTransportPolicy.all);
            try
            {
                channel.StartGathering();
                await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete, the STUN server timed out", 10);
                var before = channel._processIceServersTimer;

                channel.Restart();
                Assert.NotSame(before, channel._processIceServersTimer);

                // What the callback from before the restart does once it has found gathering complete.
                channel.StopIceServerChecks(before);

                await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "the restart's gathering complete, the STUN server timed out again", 10);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A callback of the connectivity checks timer from before a restart found the channel connected, and
        /// checks the nominated pair only once the restart has started, as when the restart comes just as the
        /// timer fires. The check leaves the restart's state alone. It used to take any state but connected for
        /// disconnected, and so set the restart's new state back to connected, on the pair from before the
        /// restart: the restart's timer then only checked that pair, not the restart's checklist, and a remote
        /// peer that kept its port looked connected to the restart before it was.
        /// </summary>
        [Fact]
        public async Task ConnectedPairCheckFromBeforeARestartLeavesTheRestartsState()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(controlling: false);
            using var first = new PeerSocket(channel, Before);
            try
            {
                first.Nominate();
                await WaitFor(() => IsConnectedTo(channel, first), "connected over the first path");
                var nominated = channel.NominatedEntry;
                var before = channel._connectivityChecksTimer;

                var states = new ConcurrentQueue<RTCIceConnectionState>();
                channel.OnIceConnectionStateChange += states.Enqueue;

                channel.Restart();
                Assert.NotSame(before, channel._connectivityChecksTimer);

                // What the callback from before the restart does once it has found the channel connected.
                channel._checks.RunConnected(nominated);

                Assert.NotEqual(RTCIceConnectionState.connected, channel.IceConnectionState);
                Assert.DoesNotContain(RTCIceConnectionState.connected, states);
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
            channel.SetRemoteCredentials(Before.User, Before.Password);
            channel.StartGathering();
            return channel;
        }

        private static bool IsConnectedTo(RtpIceChannel channel, PeerSocket peer) =>
            channel.IceConnectionState == RTCIceConnectionState.connected &&
            channel.NominatedEntry?.RemoteCandidate.DestinationEndPoint?.Port == peer.Port;

        /// <summary>
        /// Waits for a condition. A connected channel checks its pair every 4 to 6 s
        /// (CONSENT_CHECK_MAX_MS), so a wait for one of those checks needs longer than 5 s.
        /// </summary>
        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 5)
        {
            var until = DateTime.Now.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.Now > until)
                {
                    throw new TimeoutException($"Not {what} within {seconds} s.");
                }
                await Task.Delay(50);
            }
        }

        private sealed class IceCredentials
        {
            public string User { get; }
            public string Password { get; }

            public IceCredentials(string user, string password)
            {
                User = user;
                Password = password;
            }
        }

        /// <summary>
        /// One of the remote peer's sockets, with the remote peer's ICE credentials for one ICE
        /// generation. It answers the channel's checks that carry those credentials, counts the ones
        /// that don't, and can send the channel binding requests.
        /// </summary>
        private sealed class PeerSocket : IDisposable
        {
            private readonly RtpIceChannel _channel;
            private readonly IceCredentials _credentials;
            private readonly UdpClient _udp;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private readonly ConcurrentDictionary<string, TaskCompletionSource<STUNMessage>> _transactions =
                new ConcurrentDictionary<string, TaskCompletionSource<STUNMessage>>();

            private int _validChecks;
            private int _invalidChecks;
            private int _nominations;

            public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint).Port;
            public int ValidChecksReceived => _validChecks;
            public int InvalidChecksReceived => _invalidChecks;
            public int NominationsReceived => _nominations;

            /// <summary>Whether the channel's checks are answered. A socket that doesn't answer still counts them.</summary>
            public bool Answers { get; set; } = true;

            public PeerSocket(RtpIceChannel channel, IceCredentials credentials, int port = 0)
            {
                _channel = channel;
                _credentials = credentials;
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
                _ = Task.Run(Receive);
            }

            /// <summary>A host candidate for this socket, to give the channel as a remote candidate.</summary>
            public RTCIceCandidate Candidate()
            {
                var candidate = new RTCIceCandidate(RTCIceProtocol.udp, IPAddress.Loopback, (ushort)Port, RTCIceCandidateType.host);
                candidate.SetDestinationEndPoint(new IPEndPoint(IPAddress.Loopback, Port));
                return candidate;
            }

            /// <summary>Sends a USE-CANDIDATE binding request with the channel's current credentials.</summary>
            public void Nominate()
            {
                var bytes = BindingRequest(true, _channel.LocalIceUser, _channel.LocalIcePassword).ToByteBufferStringKey(_channel.LocalIcePassword, true);
                _udp.Send(bytes, bytes.Length, _channel.RTPLocalEndPoint);
            }

            /// <summary>Sends a binding request with the given local credentials of the channel and waits for the answer.</summary>
            public async Task<STUNMessage> SendAndReceive(bool useCandidate, string channelUser, string channelPassword)
            {
                var request = BindingRequest(useCandidate, channelUser, channelPassword);
                var answer = new TaskCompletionSource<STUNMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                _transactions[Encoding.ASCII.GetString(request.Header.TransactionId)] = answer;

                var bytes = request.ToByteBufferStringKey(channelPassword, true);
                _udp.Send(bytes, bytes.Length, _channel.RTPLocalEndPoint);

                var done = await Task.WhenAny(answer.Task, Task.Delay(5000));
                Assert.True(done == answer.Task, "No answer to the binding request within 5 s.");
                return await answer.Task;
            }

            private STUNMessage BindingRequest(bool useCandidate, string channelUser, string channelPassword)
            {
                var request = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
                request.Header.TransactionId = Encoding.ASCII.GetBytes(Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH));
                request.AddUsernameAttribute($"{channelUser}:{_credentials.User}");
                request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Priority, BitConverter.GetBytes(1_000_000u)));
                if (_channel.IsController)
                {
                    request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.IceControlled, NetConvert.GetBytes(1UL)));
                }
                else
                {
                    request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.IceControlling, NetConvert.GetBytes(1UL)));
                }
                if (useCandidate)
                {
                    request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.UseCandidate, null));
                }
                return request;
            }

            private async Task Receive()
            {
                while (!_cts.IsCancellationRequested)
                {
                    UdpReceiveResult received;
                    try
                    {
                        received = await _udp.ReceiveAsync();
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (SocketException)
                    {
                        continue;
                    }

                    var message = STUNMessage.ParseSTUNMessage(received.Buffer, received.Buffer.Length);
                    if (message == null)
                    {
                        continue;
                    }

                    if (message.Header.MessageType != STUNMessageTypesEnum.BindingRequest)
                    {
                        if (_transactions.TryRemove(Encoding.ASCII.GetString(message.Header.TransactionId), out var answer))
                        {
                            answer.TrySetResult(message);
                        }
                        continue;
                    }

                    var username = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Username);
                    bool valid = username != null &&
                        Encoding.UTF8.GetString(username.Value) == $"{_credentials.User}:{_channel.LocalIceUser}" &&
                        message.CheckIntegrity(Encoding.UTF8.GetBytes(_credentials.Password));

                    if (!valid)
                    {
                        Interlocked.Increment(ref _invalidChecks);
                        continue;
                    }

                    Interlocked.Increment(ref _validChecks);
                    if (message.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.UseCandidate))
                    {
                        Interlocked.Increment(ref _nominations);
                    }

                    if (!Answers)
                    {
                        continue;
                    }

                    var response = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
                    response.Header.TransactionId = message.Header.TransactionId;
                    response.AddXORMappedAddressAttribute(received.RemoteEndPoint.Address, received.RemoteEndPoint.Port);
                    var bytes = response.ToByteBufferStringKey(_credentials.Password, true);
                    _udp.Send(bytes, bytes.Length, received.RemoteEndPoint);
                }
            }

            public void Dispose()
            {
                if (!_cts.IsCancellationRequested)
                {
                    _cts.Cancel();
                    _udp.Dispose();
                }
            }
        }
    }
}
