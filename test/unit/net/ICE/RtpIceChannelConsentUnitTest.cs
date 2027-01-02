//-----------------------------------------------------------------------------
// Filename: RtpIceChannelConsentUnitTest.cs
//
// Description: Unit tests for when RtpIceChannel checks the pair in use for consent
// (RFC 7675), and how many checks can go unanswered before it's disconnected or failed.
// The channel's clock is moved on by the test, and its timer is stopped.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelConsentUnitTest : IDisposable
    {
        private const string PEER_USER = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";
        private const int STEP_MS = 100;

        private readonly Microsoft.Extensions.Logging.ILogger logger;
        private readonly RtpIceChannel _channel;
        private readonly FakeIcePeer _peer;
        private readonly ConcurrentQueue<RTCIceConnectionState> _states = new ConcurrentQueue<RTCIceConnectionState>();

        private long _nowTicks = DateTime.UtcNow.Ticks;
        private DateTime Now => new DateTime(System.Threading.Volatile.Read(ref _nowTicks), DateTimeKind.Utc);

        public RtpIceChannelConsentUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);

            _channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, null, RTCIceTransportPolicy.all);
            _channel.IsController = true;
            _channel.SetRemoteCredentials(PEER_USER, PEER_PASSWORD);
            _channel.StartGathering();
            _peer = new FakeIcePeer(_channel, PEER_USER, PEER_PASSWORD);
        }

        public void Dispose()
        {
            _channel.Close();
            _channel.Close("normal");
            _peer.Dispose();
        }

        /// <summary>
        /// Each interval between checks is random, from 4 to 6 s: 0.8 to 1.2 times 5 s, and never under 4 s
        /// (RFC 7675 Section 5.1). They used to go every 3 s exactly.
        /// </summary>
        [Fact]
        public async Task ChecksAreFourToSixSecondsApartAtRandom()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var entry = await Connect();
            var intervals = new List<double>();
            var last = Now;

            while (intervals.Count < 50)
            {
                MoveOn(STEP_MS);
                int sent = entry.TotalChecksSent;
                Assert.True(_channel._checks.RunConnected(entry));

                if (entry.TotalChecksSent > sent)
                {
                    Assert.Equal(sent + 1, entry.TotalChecksSent);
                    intervals.Add(Now.Subtract(last).TotalMilliseconds);
                    last = Now;
                    await WaitFor(() => entry.UnansweredChecks == 0, "the check answered");
                }
            }

            logger.LogDebug("Intervals {Intervals}.", string.Join(", ", intervals));
            Assert.All(intervals, x => Assert.InRange(x, 4000, 6000 + STEP_MS));
            Assert.True(intervals.Distinct().Count() > 5, "the intervals aren't random");
        }

        /// <summary>
        /// One lost check doesn't disconnect the pair, though the answers either side of it can be 12 s apart, over
        /// the 8 s timeout. The peer sends no checks of its own, as an ICE lite one doesn't.
        /// </summary>
        [Fact]
        public async Task OneLostCheckDoesNotDisconnect()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var entry = await Connect();

            int checks = 0;
            _peer.AnswerDelay = (_, _) => checks++ % 2 == 0 ? -1 : 0;

            for (int i = 0; i < 20; i++)
            {
                await RunUntilCheckSent(entry);
                await RunUntilCheckSent(entry);
                await WaitFor(() => entry.UnansweredChecks == 0, "the check after the lost one answered");
            }

            Assert.Empty(_states);
        }

        /// <summary>
        /// A peer that stops answering is disconnected after the second check it leaves unanswered, connected
        /// again if it then answers, and failed after the fourth.
        /// </summary>
        [Fact]
        public async Task APeerThatGoesQuietIsDisconnectedThenFailed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var entry = await Connect();

            _peer.AnswerDelay = (_, _) => -1;
            var quietSince = entry.LastConnectedResponseAt;
            RunUntilState(entry, RTCIceConnectionState.disconnected);
            Assert.InRange(Now.Subtract(quietSince).TotalSeconds, RtpIceChannel.DISCONNECTED_TIMEOUT_PERIOD, 13.5);
            Assert.Equal(2, entry.UnansweredChecks);

            _peer.AnswerDelay = (_, _) => 0;
            await RunUntilCheckSent(entry);
            await WaitFor(() => entry.UnansweredChecks == 0, "a check answered");
            Assert.True(_channel._checks.RunConnected(entry));
            Assert.Equal(RTCIceConnectionState.connected, _channel.IceConnectionState);

            _peer.AnswerDelay = (_, _) => -1;
            quietSince = entry.LastConnectedResponseAt;
            RunUntilState(entry, RTCIceConnectionState.failed);
            Assert.InRange(Now.Subtract(quietSince).TotalSeconds, RtpIceChannel.FAILED_TIMEOUT_PERIOD, 25.5);

            Assert.Equal(new[]
            {
                RTCIceConnectionState.disconnected, RTCIceConnectionState.connected,
                RTCIceConnectionState.disconnected, RTCIceConnectionState.failed
            }, _states);
        }

        /// <summary>
        /// A clock put back, as when the computer's time is corrected, doesn't stop the checks until it has
        /// caught up.
        /// </summary>
        [Fact]
        public async Task AClockPutBackDoesNotStopTheChecks()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var entry = await Connect();
            MoveOn(-3_600_000);

            int sent = entry.TotalChecksSent;
            Assert.True(_channel._checks.RunConnected(entry));
            Assert.Equal(sent + 1, entry.TotalChecksSent);
        }

        /// <summary>
        /// The channel's own timer sends the checks once it's connected, 4 to 6 s after the last.
        /// </summary>
        [Fact]
        public async Task TheTimerSendsTheChecks()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            _channel.AddRemoteCandidate(_peer.Candidate());
            await WaitFor(() => _channel.IceConnectionState == RTCIceConnectionState.connected, "connected");

            var took = System.Diagnostics.Stopwatch.StartNew();
            int before = _peer.Checks.Count;
            await WaitFor(() => _peer.Checks.Count > before, "a check for consent sent", 10);

            // The wait for the connection can have seen it up to 50 ms late. There's no upper limit but the
            // wait's, as a busy machine's timers can be late too.
            Assert.True(took.ElapsedMilliseconds >= IceConnectivityChecks.CONSENT_CHECK_MIN_MS - 500,
                $"the first check for consent came after {took.ElapsedMilliseconds} ms");
        }

        /// <summary>Connects to the peer, then stops the channel's timer and its clock.</summary>
        private async Task<ChecklistEntry> Connect()
        {
            _channel.Clock = () => Now;
            _channel.AddRemoteCandidate(_peer.Candidate());
            await WaitFor(() => _channel.IceConnectionState == RTCIceConnectionState.connected, "connected");
            _channel._connectivityChecksTimer.Dispose();

            var entry = _channel.NominatedEntry;
            await WaitFor(() => entry.UnansweredChecks == 0, "the checks so far answered");
            _channel.OnIceConnectionStateChange += _states.Enqueue;
            return entry;
        }

        private void MoveOn(int milliseconds) =>
            System.Threading.Interlocked.Add(ref _nowTicks, TimeSpan.FromMilliseconds(milliseconds).Ticks);

        private async Task RunUntilCheckSent(ChecklistEntry entry)
        {
            int sent = entry.TotalChecksSent;
            int received = _peer.Checks.Count;
            while (entry.TotalChecksSent == sent)
            {
                MoveOn(STEP_MS);
                Assert.True(_channel._checks.RunConnected(entry));
            }

            // The peer decides whether to answer as the check arrives.
            await WaitFor(() => _peer.Checks.Count > received, "the check received");
        }

        private void RunUntilState(ChecklistEntry entry, RTCIceConnectionState state)
        {
            for (int i = 0; i < 600 && _channel.IceConnectionState != state; i++)
            {
                MoveOn(STEP_MS);
                _channel._checks.RunConnected(entry);
            }
            Assert.Equal(state, _channel.IceConnectionState);
        }

        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 5)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > until)
                {
                    throw new TimeoutException($"Not {what} within {seconds} s.");
                }
                await Task.Delay(5);
            }
        }
    }
}
