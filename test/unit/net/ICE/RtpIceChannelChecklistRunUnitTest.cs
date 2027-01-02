//-----------------------------------------------------------------------------
// Filename: RtpIceChannelChecklistRunUnitTest.cs
//
// Description: Tests for an RtpIceChannel's runs of its checklist, one each time
// its timer fires, every Ta (RFC 8445 Section 14.2).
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
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelChecklistRunUnitTest
    {
        private const int CANDIDATES = 5;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelChecklistRunUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A run of the checklist doesn't wait for a remote candidate's mDNS name to be resolved, so runs don't
        /// pile up behind the lookups, each to send a check as soon as its own is answered rather than one
        /// every Ta (RFC 8445 Section 14.2). A name is looked up once for all of the candidate's pairs. With a
        /// relay candidate, a run used to wait for a lookup of its own for the relayed pair.
        /// </summary>
        [Fact]
        public async Task RunsDoNotWaitForMdnsLookups()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var turnServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            int remotePort = ((IPEndPoint)remote.Client.LocalEndPoint).Port;

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);

            try
            {
                STUNUri.TryParse("turn:127.0.0.1", out var uri);
                var iceServer = new IceServer(uri, 0, "user", "password") { ServerEndPoint = (IPEndPoint)turnServer.Client.LocalEndPoint };
                iceServer.Allocation.Host = channel;
                var relay = new RTCIceCandidate(RTCIceProtocol.udp, IPAddress.Loopback, 50000, RTCIceCandidateType.relay) { IceServer = iceServer };
                relay.SetDestinationEndPoint(new IPEndPoint(IPAddress.Loopback, 50000));
                channel._gatherer.RelayCandidates = new[] { relay };

                // Answered when the test says, and on its thread, as the continuations aren't made to run on another.
                var lookups = new ConcurrentQueue<(string Name, TaskCompletionSource<IPAddress[]> Answer)>();
                channel.MdnsGetAddresses = name =>
                {
                    var answer = new TaskCompletionSource<IPAddress[]>();
                    lookups.Enqueue((name, answer));
                    return answer.Task;
                };

                var checkThreads = new ConcurrentQueue<int>();
                channel.OnStunMessageSent += (message, _, _) =>
                {
                    if (message.Header.MessageType == STUNMessageTypesEnum.BindingRequest)
                    {
                        checkThreads.Enqueue(Environment.CurrentManagedThreadId);
                    }
                };

                channel.IsController = true;
                channel.SetRemoteCredentials("peer", "peerpasswordpeerpassword");
                channel.StartGathering();

                for (int i = 0; i < CANDIDATES; i++)
                {
                    channel.AddRemoteCandidate(new RTCIceCandidate(new RTCIceCandidateInit
                    {
                        candidate = $"candidate:{i + 1} 1 udp {2113937151 - i} host{i}.local {remotePort} typ host generation 0"
                    }));
                }

                await WaitFor(() => lookups.Select(x => x.Name).Distinct().Count() == CANDIDATES, "a lookup for each candidate");
                await Task.Delay(200);
                Assert.Empty(checkThreads);

                int checksOnAnswering = -1;
                var answering = new Thread(() =>
                {
                    byte address = 1;
                    foreach (var byName in lookups.ToList().GroupBy(x => x.Name))
                    {
                        address++;
                        foreach (var lookup in byName)
                        {
                            lookup.Answer.SetResult(new[] { new IPAddress(new byte[] { 127, 0, 0, address }) });
                        }
                    }
                    checksOnAnswering = checkThreads.Count(x => x == Environment.CurrentManagedThreadId);
                });
                answering.Start();
                Assert.True(answering.Join(5000));

                Assert.Equal(0, checksOnAnswering);
                Assert.Equal(CANDIDATES, lookups.Count);

                // They're sent by the runs after.
                await WaitFor(() => checkThreads.Count >= CANDIDATES, "a check on each candidate");
            }
            finally
            {
                channel.Close("normal");
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 10)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < until, $"Not {what} within {seconds} s.");
                await Task.Delay(10);
            }
        }
    }
}
