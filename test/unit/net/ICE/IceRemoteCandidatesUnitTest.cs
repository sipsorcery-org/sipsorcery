//-----------------------------------------------------------------------------
// Filename: IceRemoteCandidatesUnitTest.cs
//
// Description: Tests for an RTP ICE channel's remote candidates: which are used,
// which ICE generation they belong to, and the resolution of their host names.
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
using System.Collections.Generic;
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
    public class IceRemoteCandidatesUnitTest
    {
        private const string HOST_NAME = "peer.example.test";

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public IceRemoteCandidatesUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Each channel resolves host names with the name servers that were the default when it was made.
        /// Before, a channel made later replaced the ones of every channel there was.
        /// </summary>
        [Fact]
        public async Task ALaterChannelDoesNotReplaceTheNameServers()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var firstServer = new FakeDnsServer(IPAddress.Parse("127.0.0.2"));
            using var secondServer = new FakeDnsServer(IPAddress.Parse("127.0.0.3"));

            var first = NewChannel(firstServer);
            var second = NewChannel(secondServer);
            try
            {
                var candidate = Host(HOST_NAME);
                await first._checklist.PairAsync(candidate, first._checklist.LocalCandidate);

                Assert.Equal(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 9000), candidate.DestinationEndPoint);
                Assert.Equal(1, firstServer.Queries);
                Assert.Equal(0, secondServer.Queries);
            }
            finally
            {
                first.Close("normal");
                second.Close("normal");
            }
        }

        /// <summary>
        /// A candidate that can be used is paired and known to the source filter. One that can't is refused.
        /// </summary>
        [Fact]
        public async Task UsableCandidatesArePairedAndKnown()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var candidates = new IceRemoteCandidates(RTCIceComponent.rtp, null);
            var errors = new List<string>();
            candidates.OnCandidateError += (_, error) => errors.Add(error);

            candidates.Add(null);
            candidates.Add(Host("0.0.0.0"));
            Assert.Equal(2, errors.Count);
            Assert.Empty(candidates.GetAll());

            candidates.Add(Host("192.0.2.1"));
            Assert.True(candidates.TryTakePending(out var candidate));
            Assert.False(candidates.TryTakePending(out _));
            await candidates.ResolveAsync(candidate, null);

            Assert.True(candidates.IsKnownEndPoint(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9000)));
            Assert.True(candidates.IsKnownEndPoint(new IPEndPoint(IPAddress.Parse("::ffff:192.0.2.1"), 9000)));
            Assert.False(candidates.IsKnownEndPoint(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9001)));
        }

        /// <summary>
        /// This end's restart: what was known stays known, but isn't of the new generation, nor is a candidate
        /// that comes late with the old username fragment. The remote peer's next credentials complete it.
        /// </summary>
        [Fact]
        public void RestartStartsAGeneration()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var candidates = new IceRemoteCandidates(RTCIceComponent.rtp, null);
            Assert.False(candidates.SetCredentials("old", "password1"));
            var before = Host("192.0.2.1", "old");
            candidates.Add(before);
            candidates.SetEndOfCandidates("old");
            Assert.True(candidates.EndOfCandidates);

            candidates.AwaitRestartCredentials();
            candidates.StartGeneration();
            Assert.False(candidates.EndOfCandidates);
            Assert.False(candidates.TryTakePending(out _));
            Assert.True(candidates.IsPreviousGeneration(before));

            candidates.Add(Host("192.0.2.2", "old"));
            Assert.Empty(candidates.GetGeneration());

            // Not the remote peer's own restart.
            Assert.False(candidates.SetCredentials("new", "password2"));
            Assert.True(candidates.IsPreviousUsernameFragment("old"));

            var after = Host("192.0.2.3", "new");
            candidates.Add(after);
            Assert.Same(after, Assert.Single(candidates.GetGeneration()));
            Assert.Equal(3, candidates.GetAll().Count);

            Assert.True(candidates.SetCredentials("newer", "password3"));
        }

        /// <summary>
        /// The candidates are complete once the remote peer says so and none is waiting to be paired or being
        /// paired. An indication for other credentials is ignored.
        /// </summary>
        [Fact]
        public void CompleteOnceAllArePaired()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var candidates = new IceRemoteCandidates(RTCIceComponent.rtp, null);
            candidates.SetCredentials("user", "password");
            candidates.Add(Host("192.0.2.1"));

            candidates.SetEndOfCandidates("other");
            Assert.False(candidates.EndOfCandidates);
            candidates.SetEndOfCandidates(null);
            Assert.False(candidates.IsComplete);

            candidates.TryTakePending(out _);
            candidates.StartPairing();
            Assert.False(candidates.IsComplete);
            candidates.EndPairing();
            Assert.True(candidates.IsComplete);
        }

        /// <summary>
        /// An mDNS name is looked up with the application's callback. If a later lookup finds nothing, the
        /// address found before is kept.
        /// </summary>
        [Fact]
        public async Task MdnsNamesUseTheCallback()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var candidates = new IceRemoteCandidates(RTCIceComponent.rtp, null);
            var candidate = Host("0a8f1f5c-5c7c-4e21-9f0e-2b6c2a6f0f11.local");
            candidates.Add(candidate);

            await candidates.ResolveAsync(candidate, _ => Task.FromResult(new IPAddress[0]));
            Assert.Null(candidate.DestinationEndPoint);

            var endPoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9000);
            await candidates.ResolveAsync(candidate, _ => Task.FromResult(new[] { endPoint.Address }));
            await candidates.ResolveAsync(candidate, _ => Task.FromResult(new IPAddress[0]));
            Assert.Equal(endPoint, candidate.DestinationEndPoint);
            Assert.True(candidates.IsKnownEndPoint(endPoint));
        }

        private static RtpIceChannel NewChannel(FakeDnsServer server)
        {
            var nameServers = RtpIceChannel.DefaultNameServers;
            RtpIceChannel.DefaultNameServers = new List<DnsClient.NameServer> { new DnsClient.NameServer(server.EndPoint) };
            try
            {
                return new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            }
            finally
            {
                RtpIceChannel.DefaultNameServers = nameServers;
            }
        }

        private static RTCIceCandidate Host(string address, string usernameFragment = null)
        {
            var candidate = RTCIceCandidate.Parse($"candidate:1 1 udp 2113937151 {address} 9000 typ host generation 0");
            candidate.usernameFragment = usernameFragment;
            return candidate;
        }

        /// <summary>A DNS server on the loopback address that answers every query with one A record.</summary>
        private sealed class FakeDnsServer : IDisposable
        {
            private readonly UdpClient _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            private readonly IPAddress _answer;
            private int _queries;

            public FakeDnsServer(IPAddress answer)
            {
                _answer = answer;
                _ = Task.Run(Run);
            }

            public IPEndPoint EndPoint => (IPEndPoint)_udp.Client.LocalEndPoint;
            public int Queries => Volatile.Read(ref _queries);

            private async Task Run()
            {
                try
                {
                    while (true)
                    {
                        var query = await _udp.ReceiveAsync();
                        Interlocked.Increment(ref _queries);

                        // The question is the name's labels, each after its length, a zero, and the type and class.
                        int end = 12;
                        while (query.Buffer[end] != 0)
                        {
                            end += query.Buffer[end] + 1;
                        }
                        end += 5;

                        // One question and one answer, whose name is a pointer to the question's.
                        var response = new List<byte> { query.Buffer[0], query.Buffer[1], 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0 };
                        response.AddRange(query.Buffer.Skip(12).Take(end - 12));
                        response.AddRange(new byte[] { 0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4 });
                        response.AddRange(_answer.GetAddressBytes());
                        await _udp.SendAsync(response.ToArray(), response.Count, query.RemoteEndPoint);
                    }
                }
                catch (Exception excp) when (excp is ObjectDisposedException || excp is SocketException) { }
            }

            public void Dispose() => _udp.Dispose();
        }
    }
}
