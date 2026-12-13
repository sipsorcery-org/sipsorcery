//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionDataChannelRenegotiationTest.cs
//
// Description: A data channel added to a connected audio call between two peer
// connections. createDataChannel used to throw "No SCTP transport is
// available" (browser interop tests, bug 2). It now waits, the next offer adds
// an m=application line, and the SCTP association starts over the call's DTLS
// transport once the exchange completes (W3C WebRTC section 6.1, RFC 8841),
// whichever side offers.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 13 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.IntegrationTests
{
    public class RTCPeerConnectionDataChannelRenegotiationTest
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        private readonly ILogger logger;

        public RTCPeerConnectionDataChannelRenegotiationTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The data channel is created on the connected audio call, raises negotiationneeded, and opens on
        /// both sides once the re-offer that adds its m=application line has been answered.
        /// </summary>
        [Fact]
        public async Task DataChannelAddedToAConnectedAudioCallOpens()
        {
            var alice = CreateAudioPeer();
            var bob = CreateAudioPeer();

            try
            {
                await ConnectAsync(alice, bob);

                var negotiationNeeded = NegotiationNeeded(alice);
                var bobChannels = Announced(bob);
                var dc = await alice.createDataChannel("late");
                Assert.Equal(RTCDataChannelState.connecting, dc.readyState);
                var opened = Opened(dc);

                await WithTimeout(negotiationNeeded);
                await NegotiateAsync(alice, bob);

                await WithTimeout(opened);
                var bobChannel = await WithTimeout(bobChannels.Get("late"));
                await AssertMessagesPassAsync(dc, bobChannel);
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        /// <summary>
        /// Both sides create a data channel on the connected audio call, and the remote peer's re-offer, with
        /// its m=application line, comes first. Our channel, waiting for an exchange with one, opens once the
        /// answer has been set, as the remote peer's does.
        /// </summary>
        [Fact]
        public async Task RemoteReofferWithADataChannelOpensOursWaiting()
        {
            var alice = CreateAudioPeer();
            var bob = CreateAudioPeer();

            try
            {
                await ConnectAsync(alice, bob);

                var aliceChannels = Announced(alice);
                var bobChannels = Announced(bob);
                var aliceDc = await alice.createDataChannel("alice");
                var bobDc = await bob.createDataChannel("bob");
                var aliceOpened = Opened(aliceDc);
                var bobOpened = Opened(bobDc);

                await NegotiateAsync(bob, alice);

                await WithTimeout(Task.WhenAll(aliceOpened, bobOpened));
                await AssertMessagesPassAsync(aliceDc, await WithTimeout(bobChannels.Get("alice")));
                await AssertMessagesPassAsync(bobDc, await WithTimeout(aliceChannels.Get("bob")));
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        /// <summary>
        /// The remote peer re-offers first without a data channel m-line, so our answer has none and our data
        /// channel keeps waiting. negotiationneeded is raised for it again, and our offer opens it.
        /// </summary>
        [Fact]
        public async Task RemoteReofferWithoutADataChannelLeavesOursForOurOffer()
        {
            var alice = CreateAudioPeer();
            var bob = CreateAudioPeer();

            try
            {
                await ConnectAsync(alice, bob);

                var bobChannels = Announced(bob);
                var dc = await alice.createDataChannel("late");
                var opened = Opened(dc);

                var offer = bob.createOffer();
                await bob.setLocalDescription(offer);
                Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(offer));
                var answer = alice.createAnswer();
                var negotiationNeeded = NegotiationNeeded(alice);
                await alice.setLocalDescription(answer);
                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(answer));

                await WithTimeout(negotiationNeeded);
                Assert.Equal(RTCDataChannelState.connecting, dc.readyState);

                await NegotiateAsync(alice, bob);

                await WithTimeout(opened);
                await AssertMessagesPassAsync(dc, await WithTimeout(bobChannels.Get("late")));
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        private static RTCPeerConnection CreateAudioPeer()
        {
            var pc = new RTCPeerConnection();
            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            return pc;
        }

        private static async Task ConnectAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var connected = Task.WhenAll(ConnectedAsync(offerer), ConnectedAsync(answerer));
            await NegotiateAsync(offerer, answerer);
            await WithTimeout(connected);
            Assert.DoesNotContain(offerer.localDescription.sdp.Media, x => x.Media == SDPMediaTypesEnum.application);
        }

        private static async Task NegotiateAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
        }

        private static async Task AssertMessagesPassAsync(RTCDataChannel ours, RTCDataChannel theirs)
        {
            var oursReceived = Received(ours);
            var theirsReceived = Received(theirs);
            ours.send("ping");
            theirs.send("pong");
            Assert.Equal("ping", await WithTimeout(theirsReceived));
            Assert.Equal("pong", await WithTimeout(oursReceived));
        }

        private static Task<string> Received(RTCDataChannel channel)
        {
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.onmessage += (dc, protocol, data) => received.TrySetResult(Encoding.UTF8.GetString(data));
            return received.Task;
        }

        private static Task Opened(RTCDataChannel channel)
        {
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.onopen += () => opened.TrySetResult(true);
            if (channel.readyState == RTCDataChannelState.open)
            {
                opened.TrySetResult(true);
            }
            return opened.Task;
        }

        private static Task NegotiationNeeded(RTCPeerConnection pc)
        {
            var raised = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.onnegotiationneeded += () => raised.TrySetResult(true);
            return raised.Task;
        }

        private static Task ConnectedAsync(RTCPeerConnection pc)
        {
            var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.onconnectionstatechange += state =>
            {
                if (state == RTCPeerConnectionState.connected)
                {
                    connected.TrySetResult(true);
                }
            };
            return connected.Task;
        }

        private static async Task WithTimeout(Task task)
        {
            var completed = await Task.WhenAny(task, Task.Delay(Timeout));
            Assert.Same(task, completed);
            await task;
        }

        private static async Task<T> WithTimeout<T>(Task<T> task)
        {
            var completed = await Task.WhenAny(task, Task.Delay(Timeout));
            Assert.Same(task, completed);
            return await task;
        }

        private static AnnouncedChannels Announced(RTCPeerConnection pc) => new AnnouncedChannels(pc);

        /// <summary>The data channels the remote peer opens, by label, as ondatachannel announces them.</summary>
        private sealed class AnnouncedChannels
        {
            private readonly ConcurrentDictionary<string, TaskCompletionSource<RTCDataChannel>> _channels =
                new ConcurrentDictionary<string, TaskCompletionSource<RTCDataChannel>>();

            public AnnouncedChannels(RTCPeerConnection pc)
            {
                pc.ondatachannel += channel => Slot(channel.label).TrySetResult(channel);
            }

            public Task<RTCDataChannel> Get(string label) => Slot(label).Task;

            private TaskCompletionSource<RTCDataChannel> Slot(string label) =>
                _channels.GetOrAdd(label, _ => new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously));
        }
    }
}
