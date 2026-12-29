//-----------------------------------------------------------------------------
// Filename: RtpIceChannelRelayedReceiveUnitTest.cs
//
// Description: Tests that an ICE channel passes on what a TURN server relays to
// it as from the peer, and only what a TURN server does.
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

#pragma warning disable SIPSORCERY001 // TurnServer is for evaluation purposes.

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelRelayedReceiveUnitTest
    {
        private const string USERNAME = "user";
        private const string PASSWORD = "password";
        private const string PEER_USER = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelRelayedReceiveUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A Data indication names the peer its data is from, so one is only taken from the TURN server. One
        /// sent to the RTP socket by anybody else is dropped, whether the data in it is media or a STUN
        /// message, and the same data relayed by the server is passed on as from the peer.
        /// </summary>
        [Fact]
        public async Task DataIndicationIsOnlyTakenFromTheTurnServer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            var channel = new TestChannel(port);
            try
            {
                channel.SetRemoteCredentials(PEER_USER, PEER_PASSWORD);
                channel.StartGathering();
                using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
                using var stranger = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));

                var media = new ConcurrentQueue<(IPEndPoint From, byte Number)>();
                channel.OnRTPDataReceived += (_, from, data) => media.Enqueue((from, data[1]));
                var stun = new ConcurrentQueue<(IPEndPoint From, STUNMessage Message, bool Relayed)>();
                channel.OnStunMessageReceived += (message, from, relayed) => stun.Enqueue((from, message, relayed));

                channel.AddRemoteCandidate(peer.Candidate());
                await WaitFor(() => channel.IceConnectionState == RTCIceConnectionState.connected, "connected through the relay");

                var peerEndPoint = new IPEndPoint(IPAddress.Loopback, peer.Port);
                var forged = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
                void SendFromStranger(byte[] data) => stranger.Send(data, data.Length, new IPEndPoint(IPAddress.Loopback, channel.RTPPort));
                SendFromStranger(DataIndication(peerEndPoint, Media(1)));
                SendFromStranger(DataIndication(peerEndPoint, forged.ToByteBuffer(null, false)));

                // Sent straight to the socket after them, so once it's there they have been dealt with.
                SendFromStranger(Media(2));
                await WaitFor(() => media.Any(x => x.Number == 2), "the marker received");

                Assert.DoesNotContain(media, x => x.Number == 1);
                Assert.DoesNotContain(stun, x => x.Message.Header.TransactionId.SequenceEqual(forged.Header.TransactionId));

                var relay = channel.NominatedEntry.LocalCandidate.IceServer.RelayEndPoint;
                peer.Send(Media(3), relay);
                await WaitFor(() => media.Any(x => x.Number == 3), "the relayed media received");
                Assert.Equal(peerEndPoint, media.Single(x => x.Number == 3).From);

                // The answers to the checks came through the relay too, and the event says so.
                Assert.Contains(stun, x => x.Relayed && x.From.Equals(peerEndPoint) && x.Message.Header.MessageType == STUNMessageTypesEnum.BindingSuccessResponse);
            }
            finally
            {
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A STUN message a subclass hands in with InvokeOnStunMessageReceived is processed for ICE, then the
        /// event is raised for it, as when ICE was a subscriber of the event.
        /// </summary>
        [Fact]
        public async Task MessageHandedInByASubclassIsProcessed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = new TestChannel(null);
            try
            {
                channel.Start();
                using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                int raised = 0;
                channel.OnStunMessageReceived += (_, _, _) => raised++;

                // It has no USERNAME, so ICE answers it with an error.
                channel.HandIn(new STUNMessage(STUNMessageTypesEnum.BindingRequest), (IPEndPoint)remote.Client.LocalEndPoint);
                Assert.Equal(1, raised);

                var receive = remote.ReceiveAsync();
                Assert.Same(receive, await Task.WhenAny(receive, Task.Delay(5000)));
                var buffer = (await receive).Buffer;
                Assert.Equal(STUNMessageTypesEnum.BindingErrorResponse, STUNMessage.ParseSTUNMessage(buffer, buffer.Length).Header.MessageType);
            }
            finally
            {
                channel.Close("normal");
            }
        }

        private static byte[] DataIndication(IPEndPoint peer, byte[] data)
        {
            var indication = new STUNMessage(STUNMessageTypesEnum.DataIndication);
            indication.AddXORPeerAddressAttribute(peer.Address, peer.Port);
            indication.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, data));
            return indication.ToByteBuffer(null, false);
        }

        private static byte[] Media(byte number)
        {
            var media = new byte[20];
            media[0] = 0x80;
            media[1] = number;
            return media;
        }

        private static TurnServer StartTurnServer(out int port)
        {
            using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                port = ((IPEndPoint)probe.Client.LocalEndPoint).Port;
            }

            var server = new TurnServer(new TurnServerConfig
            {
                ListenAddress = IPAddress.Loopback,
                RelayAddress = IPAddress.Loopback,
                Port = port,
                EnableTcp = false,
                EnableUdp = true,
                Username = USERNAME,
                Password = PASSWORD
            });
            server.Start();
            return server;
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException($"Not {what} within 10 s.");
                }
                await Task.Delay(10);
            }
        }

        private sealed class TestChannel : RtpIceChannel
        {
            public TestChannel(int? turnPort) : base(
                IPAddress.Loopback,
                RTCIceComponent.rtp,
                turnPort == null ? null : new List<RTCIceServer>
                {
                    new RTCIceServer { urls = $"turn:127.0.0.1:{turnPort}", username = USERNAME, credential = PASSWORD }
                },
                turnPort == null ? RTCIceTransportPolicy.all : RTCIceTransportPolicy.relay)
            {
                IsController = true;
            }

            public void HandIn(STUNMessage message, IPEndPoint from) => InvokeOnStunMessageReceived(message, from, false);
        }
    }
}
