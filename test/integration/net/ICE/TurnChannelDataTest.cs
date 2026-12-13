//-----------------------------------------------------------------------------
// Filename: TurnChannelDataTest.cs
//
// Description: Two peer connections relayed through a TURN server reached over
// TCP, or UDP. Each binds a channel to the other's relayed address, after which
// data both ways goes in ChannelData rather than Send and Data indications.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 13 Dec 2026  Aaron Clauson   Created.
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
using Xunit;

// TurnServer is experimental; these tests use it as the relay.
#pragma warning disable SIPSORCERY001

namespace SIPSorcery.Net.IntegrationTests
{
    public class TurnChannelDataTest
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

        private readonly ILogger logger;

        public TurnChannelDataTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Once connected through the relay, each end binds a TURN channel to the other, and a data
        /// channel's messages go both ways in ChannelData: DTLS and SCTP, over TCP with its framing and
        /// padding, or over UDP, where only ChannelData from the TURN server is accepted.
        /// </summary>
        [Theory]
        [InlineData("tcp")]
        [InlineData("udp")]
        public async Task RelayedDataGoesInChannelData(string transport)
        {
            bool tcp = transport == "tcp";
            int turnPort = GetFreePort();
            using var turn = new TurnServer(new TurnServerConfig
            {
                ListenAddress = IPAddress.Loopback,
                RelayAddress = IPAddress.Loopback,
                Port = turnPort,
                EnableTcp = tcp,
                EnableUdp = !tcp,
                Username = "user",
                Password = "password",
                Realm = "channeldata-test"
            });
            turn.Start();

            var alice = new RTCPeerConnection(Relay(turnPort, transport));
            var bob = new RTCPeerConnection(Relay(turnPort, transport));

            try
            {
                var bobReceived = new ConcurrentQueue<int>();
                var aliceReceived = new ConcurrentQueue<int>();
                RTCDataChannel bobChannel = null;
                var bobOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bob.ondatachannel += channel =>
                {
                    bobChannel = channel;
                    channel.onmessage += (_, _, data) => bobReceived.Enqueue(BitConverter.ToInt32(data, 0));
                    bobOpened.TrySetResult(true);
                };

                var dc = await alice.createDataChannel("channeldata");
                dc.onmessage += (_, _, data) => aliceReceived.Enqueue(BitConverter.ToInt32(data, 0));
                var aliceOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                dc.onopen += () => aliceOpened.TrySetResult(true);

                var offer = await Task.Run(() => alice.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true }));
                await alice.setLocalDescription(offer);
                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
                var answer = await Task.Run(() => bob.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = true }));
                await bob.setLocalDescription(answer);
                Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

                var opened = Task.WhenAll(aliceOpened.Task, bobOpened.Task);
                Assert.True(await Task.WhenAny(opened, Task.Delay(Timeout)) == opened, $"The data channel did not open through the TURN server over {transport}.");

                Assert.True(await WaitForAsync(() => alice.GetRtpChannel().MediaChannelNumber != null && bob.GetRtpChannel().MediaChannelNumber != null),
                    "A TURN channel wasn't bound by both ends.");

                Assert.Equal(2, turn.Allocations.Count);
                Assert.All(turn.Allocations.Values, x => Assert.Single(x.ChannelBindings));

                const int MESSAGES = 50;
                for (int n = 1; n <= MESSAGES; n++)
                {
                    dc.send(BitConverter.GetBytes(n));
                    bobChannel.send(BitConverter.GetBytes(-n));
                }

                Assert.True(await WaitForAsync(() => bobReceived.Count == MESSAGES && aliceReceived.Count == MESSAGES),
                    $"Bob got {bobReceived.Count} and Alice {aliceReceived.Count} of {MESSAGES} messages after the channels were bound.");
                Assert.Equal(Enumerable.Range(1, MESSAGES), bobReceived);
                Assert.Equal(Enumerable.Range(1, MESSAGES).Select(x => -x), aliceReceived);

                // Nothing was RTP, so nothing could be dropped.
                Assert.Equal(0, alice.GetRtpChannel().TurnTcpMediaPacketsDropped);
                Assert.Equal(0, bob.GetRtpChannel().TurnTcpMediaPacketsDropped);
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        private static async Task<bool> WaitForAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow + Timeout;
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    return false;
                }
                await Task.Delay(50);
            }
            return true;
        }

        private static RTCConfiguration Relay(int turnPort, string transport) => new RTCConfiguration
        {
            iceServers = new List<RTCIceServer>
            {
                new RTCIceServer { urls = $"turn:127.0.0.1:{turnPort}?transport={transport}", username = "user", credential = "password" }
            },
            iceTransportPolicy = RTCIceTransportPolicy.relay
        };

        /// <summary>
        /// A port free for both TCP and UDP.
        /// </summary>
        private static int GetFreePort()
        {
            for (int attempt = 0; ; attempt++)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                try
                {
                    using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
                    return port;
                }
                catch (SocketException) when (attempt < 20)
                {
                }
                finally
                {
                    probe.Stop();
                }
            }
        }
    }
}
