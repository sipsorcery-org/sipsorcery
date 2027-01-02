//-----------------------------------------------------------------------------
// Filename: TurnClientUnitTest.cs
//
// Description: Unit tests for TurnClient, the TURN client for calls without ICE, against
// SIPSorcery's own TURN server.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 29 Dec 2026  Claude          Created.
// 02 Jan 2027  Claude          Channels, retransmissions, and a refresh the server challenges or refuses.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.SIP.App;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

// TurnServer is marked experimental as it isn't hardened for production use. It's the test's TURN server.
#pragma warning disable SIPSORCERY001

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class TurnClientUnitTest
    {
        private const string USERNAME = "user";
        private const string PASSWORD = "password";
        private const int PORT_BIND_ATTEMPTS = 10;

        /// <summary>The client refreshes 10 s before the allocation runs out, so 1 s after it's made.</summary>
        private const int ALLOCATION_LIFETIME_SECONDS = 11;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public TurnClientUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Each of the client's three requests, the Allocate, the CreatePermission and the Refresh, is
        /// accepted by a server that wants credentials.
        /// </summary>
        [Fact]
        public async Task AllocatesPermitsAndRefreshesWithCredentials()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            var rtpChannel = new RTPChannel(false, null);
            rtpChannel.Start();

            try
            {
                var client = new TurnClient($"turn:127.0.0.1:{port};{USERNAME};{PASSWORD}");
                var sent = new ConcurrentQueue<STUNMessageTypesEnum>();
                var received = new ConcurrentQueue<STUNMessageTypesEnum>();
                client.OnStunMessageSent += (message, to, relayed) => sent.Enqueue(message.Header.MessageType);
                rtpChannel.OnStunMessageReceived += (message, from, relayed) => received.Enqueue(message.Header.MessageType);
                client.SetRtpChannel(rtpChannel);

                var relay = await client.GetRelayEndPoint();
                var allocation = Assert.Single(server.Allocations).Value;
                Assert.Equal(allocation.RelayEndPoint.Port, relay.Port);

                Assert.Equal(SocketError.Success, client.CreatePermission(new IPEndPoint(IPAddress.Loopback, 9)));
                await WaitFor(() => allocation.Permissions.ContainsKey("127.0.0.1"), "a permission for the peer");

                await WaitFor(() => received.Contains(STUNMessageTypesEnum.RefreshSuccessResponse), "the allocation refreshed");
                Assert.Contains(STUNMessageTypesEnum.Allocate, sent);
                Assert.Contains(STUNMessageTypesEnum.CreatePermission, sent);
                Assert.Contains(STUNMessageTypesEnum.Refresh, sent);
            }
            finally
            {
                rtpChannel.Close("test complete");
            }
        }

        /// <summary>
        /// Data goes both ways through the relay, in Send and Data indications until a channel is bound to the
        /// peer and in ChannelData after.
        /// </summary>
        [Fact]
        public async Task RelaysDataInAChannelOnceItIsBound()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint;
            var rtpChannel = new RTPChannel(false, null);
            rtpChannel.Start();

            try
            {
                var client = new TurnClient($"turn:127.0.0.1:{port};{USERNAME};{PASSWORD}");
                client.SetRtpChannel(rtpChannel);
                var received = new ConcurrentQueue<(IPEndPoint From, byte[] Data)>();
                rtpChannel.OnRTPDataReceived += (localPort, from, data) => received.Enqueue((from, data));

                var relay = await client.GetRelayEndPoint();
                var allocation = client.IceServer.Allocation;
                client.CreatePermission(new IPEndPoint(IPAddress.Loopback, 0));
                await WaitFor(() => allocation.Reach(peerEndPoint).State == RelayPeerState.Ready, "a permission for the peer");

                await Exchange(1);
                Assert.Null(allocation.MediaChannelNumber);

                await WaitFor(() => allocation.MediaChannelNumber != null, "a channel bound");
                await Exchange(2);

                async Task Exchange(byte marker)
                {
                    var toPeer = Rtp(marker);
                    Assert.Equal(SocketError.Success, rtpChannel.SendRelay(RTPChannelSocketsEnum.RTP, peerEndPoint, toPeer, client.IceServer.ServerEndPoint));
                    var receive = peer.ReceiveAsync();
                    Assert.Same(receive, await Task.WhenAny(receive, Task.Delay(5000)));
                    var arrived = await receive;
                    Assert.Equal(toPeer, arrived.Buffer);
                    Assert.Equal(relay.Port, arrived.RemoteEndPoint.Port);

                    var fromPeer = Rtp((byte)(marker + 100));
                    await peer.SendAsync(fromPeer, fromPeer.Length, arrived.RemoteEndPoint);
                    (IPEndPoint From, byte[] Data) got = default;
                    await WaitFor(() => received.TryDequeue(out got), "the peer's data");
                    Assert.Equal(fromPeer, got.Data);
                    Assert.Equal(peerEndPoint, got.From);
                }
            }
            finally
            {
                rtpChannel.Close("test complete");
            }
        }

        /// <summary>
        /// ChannelData names its peer by a channel number alone, so it's only taken from the TURN server.
        /// </summary>
        [Fact]
        public async Task ChannelDataOnlyFromTheServer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = new ScriptedServer();
            var (client, rtpChannel) = await Connect(server);

            try
            {
                var peer = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 5000);
                client.SendTo(peer, Rtp(1));
                await WaitFor(() => client.IceServer.Allocation.MediaChannelNumber != null, "a channel bound");
                var message = TurnChannelData.Build(client.IceServer.Allocation.MediaChannelNumber.Value, Rtp(2), false);

                var from = new IPEndPoint(IPAddress.Parse("198.51.100.7"), 3478);
                var packet = message;
                Assert.False(client.TryUnwrapChannelData(ref from, ref packet));

                from = server.EndPoint;
                Assert.True(client.TryUnwrapChannelData(ref from, ref packet));
                Assert.Equal(peer, from);
                Assert.Equal(Rtp(2), packet);

                // A channel that wasn't bound.
                from = server.EndPoint;
                packet = TurnChannelData.Build(TurnChannelData.MAX_CHANNEL_NUMBER, Rtp(2), false);
                Assert.False(client.TryUnwrapChannelData(ref from, ref packet));
            }
            finally
            {
                rtpChannel.Close("test complete");
            }
        }

        /// <summary>
        /// An Allocate or a CreatePermission that's lost is sent again, with the same transaction ID.
        /// </summary>
        [Theory]
        [InlineData(STUNMessageTypesEnum.Allocate, "")]
        [InlineData(STUNMessageTypesEnum.CreatePermission, "")]
        // The client only uses UDP, where a request has to be sent again whatever the URI says.
        [InlineData(STUNMessageTypesEnum.Allocate, "?transport=tcp")]
        public async Task LostRequestIsSentAgain(STUNMessageTypesEnum type, string transport)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = new ScriptedServer();
            int lost = 0;
            server.Respond = request => request.Header.MessageType == type && lost++ == 0 ? null : server.Accept(request);
            var (client, rtpChannel) = await Connect(server, transport);

            try
            {
                client.CreatePermission(new IPEndPoint(IPAddress.Parse("192.0.2.10"), 0));
                await WaitFor(() => server.Requests(type).Count >= 2, $"a second {type}");

                var requests = server.Requests(type);
                Assert.Equal(requests[0].Header.TransactionId, requests[1].Header.TransactionId);
            }
            finally
            {
                rtpChannel.Close("test complete");
            }
        }

        /// <summary>
        /// A server whose nonce has gone stale by the time of the Refresh answers it with a 438. The Refresh is
        /// made again with the new nonce: the allocation used to be left to run out, 10 minutes into the call.
        /// </summary>
        [Fact]
        public async Task RefreshIsMadeAgainWithANewNonce()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = new ScriptedServer();
            int refreshes = 0;
            server.Respond = request => request.Header.MessageType == STUNMessageTypesEnum.Refresh && refreshes++ == 0 ?
                ScriptedServer.Error(request, STUNMessageTypesEnum.RefreshErrorResponse, 438, "Stale Nonce", "nonce2") : server.Accept(request);
            var (client, rtpChannel) = await Connect(server);

            try
            {
                var later = DateTime.UtcNow.AddSeconds(570);
                client.Clock = () => later;

                await WaitFor(() => server.Requests(STUNMessageTypesEnum.Refresh).Count >= 2, "a second Refresh");
                var nonce = server.Requests(STUNMessageTypesEnum.Refresh)[1].GetFirstAttribute(STUNAttributeTypesEnum.Nonce);
                Assert.Equal("nonce2", Encoding.UTF8.GetString(nonce.Value));

                await WaitFor(() => client.IceServer.TurnTimeToExpiry == later.AddSeconds(600), "the allocation refreshed");
            }
            finally
            {
                rtpChannel.Close("test complete");
            }
        }

        /// <summary>
        /// A server that no longer has the allocation isn't asked to refresh it for the rest of the call.
        /// </summary>
        [Fact]
        public async Task GivesUpOnARefreshTheServerKeepsRefusing()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = new ScriptedServer();
            server.Respond = request => request.Header.MessageType == STUNMessageTypesEnum.Refresh ?
                ScriptedServer.Error(request, STUNMessageTypesEnum.RefreshErrorResponse, 437, "Allocation Mismatch") : server.Accept(request);
            var (client, rtpChannel) = await Connect(server);

            try
            {
                var later = DateTime.UtcNow.AddSeconds(570);
                client.Clock = () => later;

                await WaitFor(() => server.Requests(STUNMessageTypesEnum.Refresh).Count == IceServer.MAX_ERRORS, "the Refresh refused");
                await Task.Delay(2500);
                Assert.Equal(IceServer.MAX_ERRORS, server.Requests(STUNMessageTypesEnum.Refresh).Count);
            }
            finally
            {
                rtpChannel.Close("test complete");
            }
        }

        /// <summary>
        /// An allocation belongs to the socket it was made from, so a client given another RTP channel makes another.
        /// </summary>
        [Fact]
        public async Task AnotherChannelGetsAnAllocationOfItsOwn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            var first = new RTPChannel(false, null);
            var second = new RTPChannel(false, null);
            first.Start();
            second.Start();

            try
            {
                var client = new TurnClient($"turn:127.0.0.1:{port};{USERNAME};{PASSWORD}");
                client.SetRtpChannel(first);
                var firstRelay = await client.GetRelayEndPoint();
                client.SetRtpChannel(second);
                var secondRelay = await client.GetRelayEndPoint();

                Assert.NotNull(secondRelay);
                Assert.NotEqual(firstRelay.Port, secondRelay.Port);
                Assert.Null(first.TurnClient);
                Assert.Same(client, second.TurnClient);
            }
            finally
            {
                first.Close("test complete");
                second.Close("test complete");
            }
        }

        /// <summary>
        /// A media stream's packets go through the relay UseTurn gets for it.
        /// </summary>
        [Fact]
        public async Task MediaStreamSendsThroughTheRelay()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var session = new RTPSession(false, false, false);
            session.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));

            try
            {
                var client = new TurnClient($"turn:127.0.0.1:{port};{USERNAME};{PASSWORD}");
                await session.AudioStream.UseTurn(client, IPAddress.Loopback, default);

                var offer = session.CreateOffer(IPAddress.Loopback);
                Assert.Equal(client.IceServer.RelayEndPoint.Port, offer.Media.Single().Port);

                await session.Start();
                var allocation = client.IceServer.Allocation;
                await WaitFor(() => allocation.Reach(new IPEndPoint(IPAddress.Loopback, 0)).State == RelayPeerState.Ready, "a permission for the peer");

                session.AudioStream.SetDestination((IPEndPoint)peer.Client.LocalEndPoint, null);
                session.AudioStream.SendRtpRaw(new byte[160], 160, 0, 0);

                var receive = peer.ReceiveAsync();
                Assert.Same(receive, await Task.WhenAny(receive, Task.Delay(5000)));
                Assert.Equal(client.IceServer.RelayEndPoint.Port, (await receive).RemoteEndPoint.Port);
            }
            finally
            {
                session.Close("test complete");
            }
        }

        private static byte[] Rtp(byte marker)
        {
            var packet = new byte[20];
            packet[0] = 0x80;
            packet[19] = marker;
            return packet;
        }

        private static async Task<(TurnClient, RTPChannel)> Connect(ScriptedServer server, string transport = "")
        {
            var rtpChannel = new RTPChannel(false, null);
            rtpChannel.Start();
            var client = new TurnClient($"turn:127.0.0.1:{server.EndPoint.Port}{transport};{USERNAME};{PASSWORD}");
            client.SetRtpChannel(rtpChannel);
            Assert.NotNull(await client.GetRelayEndPoint());
            return (client, rtpChannel);
        }

        /// <summary>A TURN server that answers each request as the test says, or not at all.</summary>
        private sealed class ScriptedServer : IDisposable
        {
            private readonly UdpClient _socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            private readonly ConcurrentQueue<STUNMessage> _requests = new ConcurrentQueue<STUNMessage>();

            public ScriptedServer()
            {
                EndPoint = (IPEndPoint)_socket.Client.LocalEndPoint;
                Respond = Accept;
                _ = Run();
            }

            public IPEndPoint EndPoint { get; }

            public Func<STUNMessage, STUNMessage> Respond { get; set; }

            public List<STUNMessage> Requests(STUNMessageTypesEnum type) =>
                _requests.Where(x => x.Header.MessageType == type).ToList();

            /// <summary>Accepts a request, with a challenge first for an Allocate without credentials.</summary>
            public STUNMessage Accept(STUNMessage request)
            {
                switch (request.Header.MessageType)
                {
                    case STUNMessageTypesEnum.Allocate when request.GetFirstAttribute(STUNAttributeTypesEnum.Nonce) == null:
                        return Error(request, STUNMessageTypesEnum.AllocateErrorResponse, 401, "Unauthorized", "nonce1");
                    case STUNMessageTypesEnum.Allocate:
                        var allocated = Response(request, STUNMessageTypesEnum.AllocateSuccessResponse);
                        allocated.Attributes.Add(new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORRelayedAddress, 50000, IPAddress.Loopback, request.Header.TransactionId));
                        allocated.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Lifetime, 600U));
                        return allocated;
                    case STUNMessageTypesEnum.Refresh:
                        var refreshed = Response(request, STUNMessageTypesEnum.RefreshSuccessResponse);
                        refreshed.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Lifetime, 600U));
                        return refreshed;
                    case STUNMessageTypesEnum.CreatePermission:
                        return Response(request, STUNMessageTypesEnum.CreatePermissionSuccessResponse);
                    case STUNMessageTypesEnum.ChannelBind:
                        return Response(request, STUNMessageTypesEnum.ChannelBindSuccessResponse);
                    default:
                        return null;
                }
            }

            public static STUNMessage Error(STUNMessage request, STUNMessageTypesEnum type, int code, string reason, string nonce = null)
            {
                var response = Response(request, type);
                response.Attributes.Add(new STUNErrorCodeAttribute(code, reason));
                if (nonce != null)
                {
                    response.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Encoding.UTF8.GetBytes(nonce)));
                    response.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm, Encoding.UTF8.GetBytes("test")));
                }
                return response;
            }

            private static STUNMessage Response(STUNMessage request, STUNMessageTypesEnum type)
            {
                var response = new STUNMessage(type);
                response.Header.TransactionId = request.Header.TransactionId;
                return response;
            }

            private async Task Run()
            {
                try
                {
                    while (true)
                    {
                        var packet = await _socket.ReceiveAsync();
                        if (TurnChannelData.IsChannelData(packet.Buffer[0]))
                        {
                            continue;
                        }

                        var request = STUNMessage.ParseSTUNMessage(packet.Buffer, packet.Buffer.Length);
                        _requests.Enqueue(request);
                        var response = Respond(request)?.ToByteBuffer(null, false);
                        if (response != null)
                        {
                            await _socket.SendAsync(response, response.Length, packet.RemoteEndPoint);
                        }
                    }
                }
                catch (Exception excp) when (excp is ObjectDisposedException || excp is SocketException)
                {
                    // The test is over.
                }
            }

            public void Dispose() => _socket.Dispose();
        }

        /// <summary>
        /// RTCP goes through the same allocation as RTP, whether or not it's multiplexed: sent directly, it would
        /// come from an address the remote party wasn't given, and show it ours.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task MediaStreamSendsRtcpThroughTheRelay(bool isRtcpMultiplexed)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var controlPeer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var rtcpPeer = isRtcpMultiplexed ? peer : controlPeer;
            var session = new RTPSession(false, isRtcpMultiplexed, false);
            session.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));

            try
            {
                var client = await StartRelayedSession(session, port);
                session.AudioStream.SetDestination((IPEndPoint)peer.Client.LocalEndPoint, (IPEndPoint)rtcpPeer.Client.LocalEndPoint);

                var report = GetReceiverReport(session);
                session.AudioStream.SendRtcpRaw(report);

                var receive = rtcpPeer.ReceiveAsync();
                Assert.Same(receive, await Task.WhenAny(receive, Task.Delay(5000)));
                var received = await receive;
                Assert.Equal(report, received.Buffer);
                Assert.Equal(client.IceServer.RelayEndPoint.Port, received.RemoteEndPoint.Port);
            }
            finally
            {
                session.Close("test complete");
            }
        }

        /// <summary>
        /// RTCP the remote party sends to the relay address reaches the session as the remote party's.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task MediaStreamReceivesRtcpThroughTheRelay(bool isRtcpMultiplexed)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint;
            var session = new RTPSession(false, isRtcpMultiplexed, false);
            session.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));
            var receivedFrom = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.OnReceiveReport += (from, media, report) => receivedFrom.TrySetResult(from);

            try
            {
                var client = await StartRelayedSession(session, port);
                session.AudioStream.SetDestination(peerEndPoint, peerEndPoint);

                var report = GetReceiverReport(session);
                await peer.SendAsync(report, report.Length, new IPEndPoint(IPAddress.Loopback, client.IceServer.RelayEndPoint.Port));

                Assert.Same(receivedFrom.Task, await Task.WhenAny(receivedFrom.Task, Task.Delay(5000)));
                Assert.Equal(peerEndPoint, await receivedFrom.Task);
            }
            finally
            {
                session.Close("test complete");
            }
        }

        /// <summary>
        /// A relayed call whose SDP agrees rtcp-mux gets RTCP both ways through the relay's one port, whichever side
        /// offers. The remote party has the default settings when it answers; to offer rtcp-mux it has to ask for it.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NegotiatedRtcpMuxGetsRtcpBothWaysThroughTheRelay(bool relayedOffers)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            var relayed = new RTPSession(false, false, false);
            var remote = new RTPSession(false, !relayedOffers, false, IPAddress.Loopback);
            relayed.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));
            remote.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));
            var relayedReceived = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var remoteReceived = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            relayed.OnReceiveReport += (from, media, report) => relayedReceived.TrySetResult(from);
            remote.OnReceiveReport += (from, media, report) => remoteReceived.TrySetResult(from);

            try
            {
                var client = await StartRelayedSession(relayed, port);
                await remote.Start();

                var (offerer, answerer) = relayedOffers ? (relayed, remote) : (remote, relayed);
                var offer = offerer.CreateOffer(null);
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetLocalDescription(SdpType.offer, offer));
                Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(offer.ToString())));
                var answer = answerer.CreateAnswer(null);
                Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetLocalDescription(SdpType.answer, answer));
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, SDP.ParseSDPDescription(answer.ToString())));

                var relayEndPoint = new IPEndPoint(IPAddress.Loopback, client.IceServer.RelayEndPoint.Port);
                var remoteEndPoint = new IPEndPoint(IPAddress.Loopback, remote.AudioStream.GetRTPChannel().RTPPort);
                Assert.True(relayed.AudioStream.IsRtcpMuxAgreed);
                Assert.Equal(remoteEndPoint, relayed.AudioStream.ControlDestinationEndPoint);
                Assert.Equal(relayEndPoint, remote.AudioStream.ControlDestinationEndPoint);

                relayed.AudioStream.SendRtcpRaw(GetReceiverReport(remote));
                Assert.Same(remoteReceived.Task, await Task.WhenAny(remoteReceived.Task, Task.Delay(5000)));
                Assert.Equal(relayEndPoint, await remoteReceived.Task);

                remote.AudioStream.SendRtcpRaw(GetReceiverReport(relayed));
                Assert.Same(relayedReceived.Task, await Task.WhenAny(relayedReceived.Task, Task.Delay(5000)));
                Assert.Equal(remoteEndPoint, await relayedReceived.Task);
            }
            finally
            {
                relayed.Close("test complete");
                remote.Close("test complete");
            }
        }

        /// <summary>
        /// The client keeps one channel, and it's RTP's: RTCP sent to a port of its own doesn't take it.
        /// </summary>
        [Fact]
        public async Task RtcpDoesNotTakeTheChannelFromRtp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            var rtpPeer = new IPEndPoint(IPAddress.Loopback, 40000);
            var session = new RTPSession(false, false, false);
            session.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));

            try
            {
                var client = await StartRelayedSession(session, port);
                var allocation = client.IceServer.Allocation;
                session.AudioStream.SetDestination(rtpPeer, new IPEndPoint(IPAddress.Loopback, 40001));

                session.AudioStream.SendRtpRaw(new byte[160], 160, 0, 0);
                session.AudioStream.SendRtcpRaw(GetReceiverReport(session));

                await WaitFor(() => allocation.MediaChannelNumber != null, "a channel bound");
                Assert.Equal(rtpPeer, allocation.GetChannelPeer(allocation.MediaChannelNumber.Value));
            }
            finally
            {
                session.Close("test complete");
            }
        }

        /// <summary>
        /// Starts a session whose audio is relayed, and waits until the peer, on the loopback address, is permitted.
        /// </summary>
        private static async Task<TurnClient> StartRelayedSession(RTPSession session, int turnPort)
        {
            var client = new TurnClient($"turn:127.0.0.1:{turnPort};{USERNAME};{PASSWORD}");
            await session.AudioStream.UseTurn(client, IPAddress.Loopback, default);
            await session.Start();
            var allocation = client.IceServer.Allocation;
            await WaitFor(() => allocation.Reach(new IPEndPoint(IPAddress.Loopback, 0)).State == RelayPeerState.Ready, "a permission for the peer");
            return client;
        }

        /// <summary>A receiver report on the session's audio, by whose SSRC a received one is matched to it.</summary>
        private static byte[] GetReceiverReport(RTPSession session) =>
            new RTCPCompoundPacket(
                new RTCPReceiverReport(1234, [new ReceptionReportSample(session.AudioStream.LocalTrack.Ssrc, 0, 0, 0, 0, 0, 0)]),
                new RTCPSDesReport(1234, "peer")).GetBytes();

        private static TurnServer StartTurnServer(out int port)
        {
            for (int attempt = 1; ; attempt++)
            {
                using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    port = ((IPEndPoint)probe.LocalEndPoint).Port;
                }

                var server = new TurnServer(new TurnServerConfig
                {
                    ListenAddress = IPAddress.Loopback,
                    RelayAddress = IPAddress.Loopback,
                    Port = port,
                    EnableTcp = false,
                    EnableUdp = true,
                    Username = USERNAME,
                    Password = PASSWORD,
                    DefaultLifetimeSeconds = ALLOCATION_LIFETIME_SECONDS,
                });

                try
                {
                    server.Start();
                    return server;
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    // The port went between the probe closing and the server binding it.
                    server.Dispose();
                }
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Not {what} within 10 s.");
                await Task.Delay(50);
            }
        }
    }
}
