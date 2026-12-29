//-----------------------------------------------------------------------------
// Filename: TurnClientAllocationUnitTest.cs
//
// Description: Unit tests for the client's end of a TURN allocation, with a host
// that records what it sends and a clock the tests move.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 29 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class TurnClientAllocationUnitTest
    {
        private static readonly IPEndPoint _peer = new IPEndPoint(IPAddress.Parse("203.0.113.5"), 5000);
        private static readonly IPEndPoint _turnServer = new IPEndPoint(IPAddress.Parse("141.101.90.1"), 3478);

        private readonly Microsoft.Extensions.Logging.ILogger logger;
        private readonly Host _host = new Host();
        private DateTime _now = new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

        public TurnClientAllocationUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A permission is for an address (RFC 8656 Section 9), so two peers at one share it: one request,
        /// and one answer for both.
        /// </summary>
        [Fact]
        public void PeersAtOneAddressShareAPermission()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation();
            var other = new IPEndPoint(_peer.Address, 6000);

            Assert.Equal(RelayPeerState.Pending, allocation.Reach(_peer).State);
            Assert.Equal(RelayPeerState.Pending, allocation.Reach(other).State);
            var request = Assert.Single(_host.Requests);
            Assert.Equal(STUNMessageTypesEnum.CreatePermission, request.Header.MessageType);

            Assert.True(allocation.GotPeerResponse(Response(STUNMessageTypesEnum.CreatePermissionSuccessResponse, request), _turnServer));

            Assert.Equal(RelayPeerState.Ready, allocation.Reach(_peer).State);
            Assert.Equal(RelayPeerState.Ready, allocation.Reach(other).State);
            Assert.Equal(RelayPeerState.Pending, allocation.Reach(new IPEndPoint(IPAddress.Parse("203.0.113.6"), 5000)).State);
            Assert.Equal((_peer.Address, RelayPeerState.Ready), _host.StateChanges.Single());
        }

        /// <summary>
        /// Over UDP a CreatePermission that isn't answered is sent again with the same transaction ID, after
        /// 500 ms and then twice as long each time, 7 times in all (RFC 8489 Section 6.2.1). It's then given
        /// up on, 39.5 s after the first, and asking again is another transaction.
        /// </summary>
        [Fact]
        public void UnansweredPermissionIsSentAgainOverUdp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation();
            var start = _now;
            allocation.Reach(_peer);

            var sentAt = new List<double> { 0 };
            while (_now < start.AddSeconds(39.4))
            {
                _now = _now.AddMilliseconds(50);
                int before = _host.Requests.Count;
                allocation.SendDueRequests();
                allocation.Reach(_peer);
                if (_host.Requests.Count > before)
                {
                    sentAt.Add((_now - start).TotalSeconds);
                }
            }

            Assert.Equal(new[] { 0, 0.5, 1.5, 3.5, 7.5, 15.5, 31.5 }, sentAt.Select(x => Math.Round(x, 2)));
            Assert.Single(_host.Requests.Select(TransactionID).Distinct());
            Assert.Equal(7, allocation.Reach(_peer).RequestsSent);

            _now = start.AddSeconds(39.5);
            allocation.SendDueRequests();
            Assert.Equal(7, _host.Requests.Count);

            Assert.Equal(RelayPeerState.Pending, allocation.Reach(_peer).State);
            Assert.Equal(8, _host.Requests.Count);
            Assert.Equal(2, _host.Requests.Select(TransactionID).Distinct().Count());
        }

        /// <summary>
        /// Over TCP a request is sent once (RFC 8489 Section 6.2.2), unless it couldn't be sent.
        /// </summary>
        [Theory]
        [InlineData(SocketError.Success, 1)]
        [InlineData(SocketError.NotConnected, 2)]
        public void PermissionIsSentOnceOverTcp(SocketError sendResult, int expected)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation("turn:141.101.90.1:3478?transport=tcp");
            _host.SendResult = sendResult;
            allocation.Reach(_peer);
            _host.SendResult = SocketError.Success;

            for (int i = 0; i < 30; i++)
            {
                _now = _now.AddSeconds(1);
                allocation.SendDueRequests();
                allocation.Reach(_peer);
            }

            Assert.Equal(expected, _host.Requests.Count);
            Assert.Single(_host.Requests.Select(TransactionID).Distinct());
        }

        /// <summary>
        /// A stale nonce is answered at once with another request with the new nonce. A server that goes on
        /// challenging isn't asked forever.
        /// </summary>
        [Fact]
        public void ChallengedPermissionIsAskedForAgain()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation();
            allocation.Reach(_peer);

            for (int i = 1; i < IceServer.MAX_ERRORS; i++)
            {
                var challenge = Response(STUNMessageTypesEnum.CreatePermissionErrorResponse, _host.Requests.Last(), 438, "Stale Nonce");
                challenge.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Encoding.ASCII.GetBytes($"nonce{i}")));
                allocation.GotPeerResponse(challenge, _turnServer);

                Assert.Equal(i + 1, _host.Requests.Count);
                Assert.Equal($"nonce{i}", Encoding.ASCII.GetString(allocation.Server.Nonce));
                Assert.Equal(RelayPeerState.Pending, allocation.Reach(_peer).State);
            }

            Assert.Equal(_host.Requests.Count, _host.Requests.Select(TransactionID).Distinct().Count());

            allocation.GotPeerResponse(Response(STUNMessageTypesEnum.CreatePermissionErrorResponse, _host.Requests.Last(), 438, "Stale Nonce"), _turnServer);
            Assert.Equal(RelayPeerState.Refused, allocation.Reach(_peer).State);
            Assert.Equal(IceServer.MAX_ERRORS, _host.Requests.Count);
        }

        /// <summary>
        /// A refused peer isn't asked for again, except by an ICE restart. The reason is kept for the
        /// diagnostics, for an error response without the ERROR-CODE it should have too.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void RefusedPeerIsAskedForAgainOnlyByARestart(bool withErrorCode)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation();
            allocation.Reach(_peer);
            allocation.GotPeerResponse(withErrorCode ?
                Response(STUNMessageTypesEnum.CreatePermissionErrorResponse, _host.Requests.Single(), 403, "Forbidden") :
                Response(STUNMessageTypesEnum.CreatePermissionErrorResponse, _host.Requests.Single()), _turnServer);

            var status = allocation.Reach(_peer);
            Assert.Equal(RelayPeerState.Refused, status.State);
            Assert.StartsWith(withErrorCode ? "403 Forbidden" : "with no ERROR-CODE", status.Error);
            Assert.Equal(_now, status.AnsweredAt);
            Assert.Equal((_peer.Address, RelayPeerState.Refused), _host.StateChanges.Single());
            Assert.Single(_host.Requests);

            allocation.StartConfirming();
            Assert.Equal(RelayPeerState.Pending, allocation.Reach(_peer).State);
            Assert.Equal(2, _host.Requests.Count);
        }

        /// <summary>
        /// A permission lasts 5 minutes (RFC 8656 Section 9). It's refreshed after 4, and good until the 5
        /// are up if the refresh isn't answered.
        /// </summary>
        [Fact]
        public void PermissionIsRefreshedBeforeItExpires()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation();
            Grant(allocation, _peer);

            _now = _now.AddSeconds(239);
            allocation.Reach(_peer);
            Assert.Single(_host.Requests);

            _now = _now.AddSeconds(2);
            Assert.Equal(RelayPeerState.Ready, allocation.Reach(_peer).State);
            Assert.Equal(2, _host.Requests.Count);
            Assert.NotEqual(TransactionID(_host.Requests[0]), TransactionID(_host.Requests[1]));

            _now = _now.AddSeconds(59);
            Assert.Equal(RelayPeerState.Pending, allocation.Reach(_peer).State);
        }

        /// <summary>
        /// Data relayed from a peer proves the server has a permission for it, whether or not its answer to
        /// the request for one has come.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void DataFromAPeerProvesItsPermission(bool asked)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation();
            if (asked)
            {
                allocation.Reach(_peer);
            }

            Assert.Equal(RelayPeerState.Ready, allocation.GotDataFrom(_peer).State);
            Assert.Equal(RelayPeerState.Ready, allocation.GotDataFrom(_peer).State);
            Assert.Equal(RelayPeerState.Ready, allocation.Reach(_peer).State);
            Assert.Equal((_peer.Address, RelayPeerState.Ready), _host.StateChanges.Single());
            Assert.Equal(asked ? 1 : 0, _host.Requests.Count);
        }

        /// <summary>
        /// Data goes in Send indications until a channel is bound to the peer in use, then in ChannelData.
        /// An allocation the server has lost takes its channels and permissions with it (RFC 8656 Section
        /// 8.3), so data goes in Send indications again, and both are asked for on the next one.
        /// </summary>
        [Fact]
        public void LostAllocationTakesItsChannelsAndPermissions()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation();
            Grant(allocation, _peer);
            allocation.SendTo(_peer, new byte[20], true);
            Assert.NotNull(_host.Relayed.Last().Indication);

            allocation.KeepAlive(_peer);
            var bind = _host.Requests.Last();
            Assert.Equal(STUNMessageTypesEnum.ChannelBind, bind.Header.MessageType);
            Assert.True(allocation.GotPeerResponse(Response(STUNMessageTypesEnum.ChannelBindSuccessResponse, bind), _turnServer));

            allocation.SendTo(_peer, new byte[20], true);
            Assert.Null(_host.Relayed.Last().Indication);
            Assert.Equal(24, _host.Relayed.Last().Message.Length);
            ushort number = allocation.MediaChannelNumber.Value;
            Assert.Equal(_peer, allocation.GetChannelPeer(number));

            allocation.StartConfirming();
            var mismatch = new STUNMessage(STUNMessageTypesEnum.RefreshErrorResponse);
            mismatch.Header.TransactionId = Encoding.ASCII.GetBytes(allocation.Server.TransactionID);
            mismatch.Attributes.Add(new STUNErrorCodeAttribute(IceServer.TURN_ALLOCATION_MISMATCH_ERROR_CODE, "Allocation Mismatch"));
            allocation.Server.GotStunResponse(mismatch, _turnServer);

            Assert.Null(allocation.MediaChannelNumber);
            Assert.Null(allocation.GetChannelPeer(number));
            allocation.SendTo(_peer, new byte[20], true);
            Assert.NotNull(_host.Relayed.Last().Indication);

            allocation.TimeToExpiry = _now.AddMinutes(10);
            Assert.Equal(RelayPeerState.Pending, allocation.KeepAlive(_peer).State);
            Assert.Equal(STUNMessageTypesEnum.CreatePermission, _host.Requests.Last().Header.MessageType);
        }

        /// <summary>
        /// Data in a buffer whose owner is released once the data has been framed is copied into a Send
        /// indication that's reported, as whoever it's reported to may keep it. One that isn't reported isn't
        /// passed on, so the data isn't copied for it. Either way, the owner is released.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SendIndicationOfOwnedDataIsReportedOnlyWithACopy(bool reports)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Arrange

            var allocation = NewAllocation();
            _host.ReportsSentIndications = reports;
            var data = new byte[] { 1, 2, 3, 4 };
            var owner = new DisposalCounter();

            // Act

            allocation.SendTo(_peer, data, owner, true);
            data[0] = 0xFF;

            // Assert

            Assert.Equal(1, owner.Disposals);
            var indication = _host.Relayed.Last().Indication;
            if (reports)
            {
                Assert.Equal(new byte[] { 1, 2, 3, 4 }, indication.GetFirstAttribute(STUNAttributeTypesEnum.Data).Value.ToArray());
            }
            else
            {
                Assert.Null(indication);
            }
        }

        /// <summary>
        /// Over TCP an unanswered ChannelBind isn't sent again, and is given up on when the last over UDP
        /// would have been: data goes on in Send indications.
        /// </summary>
        [Theory]
        [InlineData("turn:141.101.90.1:3478", 5)]
        [InlineData("turn:141.101.90.1:3478?transport=tcp", 1)]
        public void UnansweredChannelIsGivenUpOn(string uri, int expected)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation(uri);
            Grant(allocation, _peer);

            for (int i = 0; i < 20; i++)
            {
                allocation.KeepAlive(_peer);
                _now = _now.AddSeconds(2);
            }

            var binds = _host.Requests.Where(x => x.Header.MessageType == STUNMessageTypesEnum.ChannelBind).ToList();
            Assert.Equal(expected, binds.Count);
            Assert.Single(binds.Select(TransactionID).Distinct());
            Assert.Null(allocation.MediaChannelNumber);
        }

        /// <summary>
        /// A response that answers no outstanding request changes nothing.
        /// </summary>
        [Fact]
        public void ResponseToNoRequestIsIgnored()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var allocation = NewAllocation();
            allocation.Reach(_peer);
            var other = new STUNMessage(STUNMessageTypesEnum.CreatePermission);

            Assert.False(allocation.GotPeerResponse(Response(STUNMessageTypesEnum.CreatePermissionSuccessResponse, other), _turnServer));
            Assert.False(allocation.GotPeerResponse(Response(STUNMessageTypesEnum.ChannelBindSuccessResponse, _host.Requests.Single()), _turnServer));
            Assert.Equal(RelayPeerState.Pending, allocation.Reach(_peer).State);
            Assert.Empty(_host.StateChanges);
        }

        /// <summary>
        /// Which refusals are expected: a TURN server at a public address can't reach a peer at a private, shared,
        /// loopback, link-local or IPv6 unique-local address. A TURN server on the same private network can, and a
        /// public peer is reachable from anywhere, so a refusal for either is worth a warning.
        /// </summary>
        [Theory]
        [InlineData("141.101.90.1", "192.168.1.123", true)]
        [InlineData("141.101.90.1", "10.1.2.3", true)]
        [InlineData("141.101.90.1", "172.20.0.1", true)]
        [InlineData("141.101.90.1", "169.254.10.1", true)]
        [InlineData("141.101.90.1", "100.64.0.1", true)]
        [InlineData("141.101.90.1", "127.0.0.1", true)]
        [InlineData("::ffff:141.101.90.1", "192.168.1.123", true)]
        [InlineData("2606:4700::6810:1", "fdec:d98b:83d0:4340::1", true)]
        [InlineData("2606:4700::6810:1", "fe80::1", true)]
        [InlineData("141.101.90.1", "203.0.113.5", false)]
        [InlineData("141.101.90.1", "172.32.0.1", false)]
        [InlineData("2606:4700::6810:1", "2001:db8::1", false)]
        [InlineData("192.168.1.10", "192.168.1.123", false)]
        [InlineData("10.0.0.5", "10.0.0.9", false)]
        public void PrivatePeerOfPublicRelay(string relay, string peer, bool expected)
        {
            Assert.Equal(expected, TurnClientAllocation.IsPrivatePeerOfPublicRelay(IPAddress.Parse(relay), IPAddress.Parse(peer)));
        }

        private TurnClientAllocation NewAllocation(string uri = "turn:141.101.90.1:3478")
        {
            Assert.True(STUNUri.TryParse(uri, out var stunUri));
            var server = new IceServer(stunUri, 1, "user", "pass") { Clock = () => _now, ServerEndPoint = _turnServer };
            server.Allocation.Host = _host;
            server.Allocation.RelayEndPoint = new IPEndPoint(_turnServer.Address, 50000);
            server.Allocation.TimeToExpiry = _now.AddHours(1);
            return server.Allocation;
        }

        private void Grant(TurnClientAllocation allocation, IPEndPoint peer)
        {
            allocation.Reach(peer);
            Assert.True(allocation.GotPeerResponse(Response(STUNMessageTypesEnum.CreatePermissionSuccessResponse, _host.Requests.Last()), _turnServer));
        }

        private static string TransactionID(STUNMessage message) => Encoding.ASCII.GetString(message.Header.TransactionId);

        private static STUNMessage Response(STUNMessageTypesEnum type, STUNMessage request, int errorCode = 0, string reason = null)
        {
            var response = new STUNMessage(type);
            response.Header.TransactionId = request.Header.TransactionId;
            if (errorCode != 0)
            {
                response.Attributes.Add(new STUNErrorCodeAttribute(errorCode, reason));
            }
            return response;
        }

        /// <summary>Records what the allocation sends and reports.</summary>
        private sealed class Host : ITurnAllocationHost
        {
            private ushort _nextChannel = TurnChannelData.MIN_CHANNEL_NUMBER;

            public List<STUNMessage> Requests { get; } = new List<STUNMessage>();
            public List<(byte[] Message, STUNMessage Indication)> Relayed { get; } = new List<(byte[], STUNMessage)>();
            public List<(IPAddress Peer, RelayPeerState State)> StateChanges { get; } = new List<(IPAddress, RelayPeerState)>();
            public SocketError SendResult { get; set; } = SocketError.Success;

            public bool ReportsSentIndications { get; set; } = true;

            public SocketError SendToServer(IceServer server, STUNMessage request)
            {
                Requests.Add(request);
                return SendResult;
            }

            // The message is copied, as its buffer goes back to the pool once it has been sent.
            public SocketError SendRelayed(IceServer server, ReadOnlyMemory<byte> message, IDisposable memoryOwner, bool isMedia, STUNMessage indication)
            {
                using var owner = memoryOwner;
                Relayed.Add((message.ToArray(), indication));
                return SendResult;
            }

            public bool TryTakeChannelNumber(TurnClientAllocation allocation, out ushort channelNumber)
            {
                channelNumber = _nextChannel++;
                return true;
            }

            public void RelayPeerStateChanged(TurnClientAllocation allocation, IPAddress peer, RelayPeerStatus status) =>
                StateChanges.Add((peer, status.State));
        }

        /// <summary>Counts how many times it's disposed of.</summary>
        private sealed class DisposalCounter : IDisposable
        {
            public int Disposals { get; private set; }

            public void Dispose() => Disposals++;
        }
    }
}
