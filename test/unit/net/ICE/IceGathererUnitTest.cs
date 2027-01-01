//-----------------------------------------------------------------------------
// Filename: IceGathererUnitTest.cs
//
// Description: Tests for an IceGatherer alone: the test calls CheckServers, which
// a channel's timer does, records the requests it sends and gives it the servers'
// answers. Nothing is sent, and time moves only when the test says.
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
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class IceGathererUnitTest : IDisposable
    {
        private const string STUN = "stun:192.0.2.1:3478";
        private const string STUN_2 = "stun:192.0.2.2:3478";
        private const string TURN = "turn:192.0.2.3:3478";

        private static readonly IPEndPoint _mapped = new IPEndPoint(IPAddress.Parse("203.0.113.1"), 40000);
        private static readonly IPEndPoint _relayed = new IPEndPoint(IPAddress.Parse("192.0.2.3"), 50000);

        private readonly Microsoft.Extensions.Logging.ILogger logger;
        private readonly Socket _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        private readonly Host _host = new Host();
        private readonly List<string> _events = new List<string>();
        private DateTime _now = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public IceGathererUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
            _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        }

        public void Dispose() => _socket.Dispose();

        /// <summary>
        /// Without servers, gathering is the host candidates, and is complete when Start returns. With the
        /// relay policy there are none.
        /// </summary>
        [Theory]
        [InlineData(RTCIceTransportPolicy.all, new[] { "gathering", "host", "complete" })]
        [InlineData(RTCIceTransportPolicy.relay, new[] { "gathering", "complete" })]
        public void WithoutServersCompletesAtOnce(RTCIceTransportPolicy policy, string[] expected)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var gatherer = NewGatherer(policy);

            Assert.False(gatherer.Start(_socket));

            Assert.Equal(expected, _events);
            Assert.All(gatherer.Candidates, x =>
            {
                Assert.Equal(((IPEndPoint)_socket.LocalEndPoint).Port, x.port);
                Assert.Equal("user1", x.usernameFragment);
            });
        }

        /// <summary>
        /// Two STUN servers that see the same address give one server reflexive candidate (RFC 8445 Section
        /// 5.1.3), and gathering completes with the second answer.
        /// </summary>
        [Fact]
        public async Task OneServerReflexiveCandidatePerAddress()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var gatherer = NewGatherer(RTCIceTransportPolicy.all, STUN, STUN_2);
            Assert.True(gatherer.Start(_socket));
            gatherer.CheckServers();
            Assert.Equal(2, _host.Requests.Count);

            await Answer(gatherer, _host.Requests[0], STUNMessageTypesEnum.BindingSuccessResponse);
            Assert.Equal(RTCIceGatheringState.gathering, gatherer.State);
            await Answer(gatherer, _host.Requests[1], STUNMessageTypesEnum.BindingSuccessResponse);

            Assert.Equal(new[] { "gathering", "host", "srflx", "complete" }, _events);
        }

        /// <summary>
        /// A TURN server's relay candidate is raised and paired before gathering completes, and completes it
        /// though the other server has been given up on.
        /// </summary>
        [Fact]
        public async Task RelayCandidateIsPairedAndASilentServerGivenUpOn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var gatherer = NewGatherer(RTCIceTransportPolicy.all, TURN, STUN);
            gatherer.Start(_socket);
            gatherer.CheckServers();

            await Answer(gatherer, Request(STUNMessageTypesEnum.Allocate), STUNMessageTypesEnum.AllocateSuccessResponse);
            Assert.Equal(new[] { "gathering", "host", "srflx", "relay", "paired" }, _events);

            _now = _now.AddSeconds(5);
            gatherer.CheckServers();
            Assert.Equal("complete", _events.Last());
            Assert.Equal(SocketError.TimedOut, gatherer.Resolver.IceServers.Values.Single(x => !x.IsTurn).Error);

            // Nothing more is sent once it's complete.
            int sent = _host.Requests.Count;
            _now = _now.AddSeconds(5);
            gatherer.CheckServers();
            Assert.Equal(sent, _host.Requests.Count);
        }

        /// <summary>
        /// A restart gathers again, with the new username fragment. The TURN allocation is kept, confirmed with
        /// a Refresh, and its candidates are the restart's.
        /// </summary>
        [Fact]
        public async Task RestartGathersAgainOnTheSameAllocation()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var gatherer = NewGatherer(RTCIceTransportPolicy.relay, TURN);
            gatherer.Start(_socket);
            gatherer.CheckServers();
            await Answer(gatherer, Request(STUNMessageTypesEnum.Allocate), STUNMessageTypesEnum.AllocateSuccessResponse);
            Assert.Equal(RTCIceGatheringState.complete, gatherer.State);
            _events.Clear();

            gatherer.UsernameFragment = "user2";
            gatherer.Restart();
            Assert.Equal(RTCIceGatheringState.@new, gatherer.State);
            Assert.Empty(gatherer.Candidates);
            Assert.Empty(gatherer.RelayCandidates);

            gatherer.Start(_socket);
            gatherer.CheckServers();
            await Answer(gatherer, Request(STUNMessageTypesEnum.Refresh), STUNMessageTypesEnum.RefreshSuccessResponse);

            Assert.Equal(new[] { "gathering", "relay", "paired", "complete" }, _events);
            var relay = Assert.Single(gatherer.RelayCandidates);
            Assert.Equal("user2", relay.usernameFragment);
            Assert.Equal(_relayed.Port, relay.port);
            Assert.Single(_host.Requests, x => x.Header.MessageType == STUNMessageTypesEnum.Allocate);
        }

        private IceGatherer NewGatherer(RTCIceTransportPolicy policy, params string[] urls)
        {
            var servers = urls.Select(x => new RTCIceServer { urls = x, username = "user", credential = "password" }).ToList();
            var connections = new IceServerConnections(servers, null, 0, null, null, (_, _, _, _) => { }, () => false, () => _now);
            var gatherer = new IceGatherer(servers, policy, null, false, connections, _host,
                _ =>
                {
                    _events.Add("paired");
                    return Task.CompletedTask;
                },
                () => _now)
            {
                UsernameFragment = "user1"
            };
            gatherer.OnCandidate += x => _events.Add(x.type.ToString());
            gatherer.OnStateChange += x => _events.Add(x.ToString());
            return gatherer;
        }

        private STUNMessage Request(STUNMessageTypesEnum type) => _host.Requests.Last(x => x.Header.MessageType == type);

        private static Task Answer(IceGatherer gatherer, STUNMessage request, STUNMessageTypesEnum type)
        {
            var response = new STUNMessage(type);
            response.Header.TransactionId = request.Header.TransactionId;
            if (type != STUNMessageTypesEnum.RefreshSuccessResponse)
            {
                response.Attributes.Add(new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORMappedAddress, _mapped.Port, _mapped.Address, request.Header.TransactionId));
            }
            if (type == STUNMessageTypesEnum.AllocateSuccessResponse)
            {
                response.Attributes.Add(new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORRelayedAddress, _relayed.Port, _relayed.Address, request.Header.TransactionId));
            }

            var server = gatherer.FindServer(request.Header.TransactionId);
            Assert.NotNull(server);
            return gatherer.GotResponse(server, response, server.ServerEndPoint);
        }

        /// <summary>Records the requests sent to the servers.</summary>
        private sealed class Host : ITurnAllocationHost
        {
            public List<STUNMessage> Requests { get; } = new List<STUNMessage>();

            public SocketError SendToServer(IceServer server, STUNMessage request)
            {
                Requests.Add(request);
                return SocketError.Success;
            }

            public SocketError SendRelayed(IceServer server, byte[] message, bool isMedia, STUNMessage indication) => SocketError.Success;

            public bool TryTakeChannelNumber(TurnClientAllocation allocation, out ushort channelNumber)
            {
                channelNumber = 0;
                return false;
            }

            public void RelayPeerStateChanged(TurnClientAllocation allocation, IPAddress peer, RelayPeerStatus status) { }
        }
    }
}
